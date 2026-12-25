using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using AvatarAssetLoader.Core.Packages;

namespace AvatarAssetLoader.Core.Tests;

public class PackageTests : TempFolder
{
    private async Task<MergePlan> Plan(params string[] files) =>
        MergePlan.Create(await Task.WhenAll(files.Select(f => PackageReader.ReadAsync(f))));

    [Theory]
    [InlineData("")]
    [InlineData("./")]
    public async Task 中身を読み取れる(string prefix)
    {
        var p = await PackageReader.ReadAsync(MakePackage("a.unitypackage", prefix, (1, "Assets/A", null), (2, "Assets/A/日本語.png", "x")));
        Assert.Equal(["Assets/A", "Assets/A/日本語.png"], p.Assets.Select(a => a.Path));
        Assert.Equal([true, false], p.Assets.Select(a => a.IsFolder));
    }

    [Fact]
    public async Task 結合すると全アセットが入り元ファイルは変わらない()
    {
        var a = MakePackage("a.unitypackage", (1, "Assets/A/a.png", "aaa"));
        var b = MakePackage("b.unitypackage", (2, "Assets/B/b.png", "bbb"));
        var before = (File.ReadAllBytes(a), File.ReadAllBytes(b));

        var output = await PackageMerger.MergeAsync(await Plan(a, b), Path.Combine(Root, "out"));

        var merged = await PackageReader.ReadAsync(output);
        Assert.Equal(["Assets/A/a.png", "Assets/B/b.png"], merged.Assets.Select(x => x.Path));
        Assert.Equal((await PackageReader.ReadAsync(a)).Assets[0], merged.Assets[0]);
        Assert.Equal(before.Item1, File.ReadAllBytes(a));
        Assert.Equal(before.Item2, File.ReadAllBytes(b));
    }

    [Fact]
    public async Task 結合ファイルを標準のtarで展開できる()
    {
        if (OperatingSystem.IsWindows()) return;
        var output = await PackageMerger.MergeAsync(await Plan(
            MakePackage("a.unitypackage", (1, "Assets/a.png", "aaa")), MakePackage("b.unitypackage", (2, "Assets/b.png", "bbb"))), Root);
        using var tar = Process.Start(new ProcessStartInfo("tar", ["-tzf", output]) { RedirectStandardOutput = true })!;
        var lines = (await tar.StandardOutput.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        await tar.WaitForExitAsync();
        Assert.Equal(0, tar.ExitCode);
        Assert.Equal(8, lines.Length);
    }

    [Fact]
    public async Task 大きなファイルも内容を保って結合し一時ファイルを残さない()
    {
        var big = new string('あ', 15_000_000); // UTF-8で45MB
        var a = MakePackage("a.unitypackage", (1, "Assets/big.bin", big));
        var output = Path.Combine(Root, "out");
        var merged = await PackageReader.ReadAsync(await PackageMerger.MergeAsync(await Plan(a, MakePackage("b.unitypackage", (2, "Assets/b", "b"))), output));
        Assert.Equal((await PackageReader.ReadAsync(a)).Assets[0], merged.Assets[0]);
        Assert.Single(Directory.GetFiles(output));
    }

    [Fact]
    public async Task 内容まで同じ重複は警告せず1つにまとめる()
    {
        var plan = await Plan(MakePackage("a.unitypackage", (1, "Assets/s.shader", "x")), MakePackage("b.unitypackage", (1, "Assets/s.shader", "x")));
        Assert.Empty(plan.Conflicts);
        Assert.Single((await PackageReader.ReadAsync(await PackageMerger.MergeAsync(plan, Root))).Assets);
    }

    [Fact]
    public async Task 内容が違えば警告し後ろを優先する()
    {
        var a = MakePackage("a.unitypackage", (1, "Assets/s.shader", "old"));
        var b = MakePackage("b.unitypackage", (1, "Assets/s.shader", "new"));
        var plan = await Plan(a, b);

        var c = Assert.Single(plan.Conflicts);
        Assert.Equal((ConflictKind.DifferentContent, "b.unitypackage"), (c.Kind, c.Winner));
        var merged = await PackageReader.ReadAsync(await PackageMerger.MergeAsync(plan, Root));
        Assert.Equal((await PackageReader.ReadAsync(b)).Assets, merged.Assets);
    }

    [Fact]
    public async Task 保存先だけ同じ場合も警告し後ろだけを残す()
    {
        var plan = await Plan(MakePackage("a.unitypackage", (1, "Assets/x.png", "a")), MakePackage("b.unitypackage", (2, "Assets/X.png", "b")));
        Assert.Equal(ConflictKind.SharedPath, Assert.Single(plan.Conflicts).Kind);
        var merged = await PackageReader.ReadAsync(await PackageMerger.MergeAsync(plan, Root));
        Assert.Equal(FakeGuid(2), Assert.Single(merged.Assets).Guid);
    }

    [Fact]
    public async Task フォルダの重なりは警告しない()
    {
        var plan = await Plan(MakePackage("a.unitypackage", (1, "Assets/T", null)), MakePackage("b.unitypackage", (2, "Assets/T", null)));
        Assert.Empty(plan.Conflicts);
    }

    [Fact]
    public async Task 一件だけなら元のファイルをそのまま使う()
    {
        var a = MakePackage("a.unitypackage", (1, "Assets/a.png", "a"));
        Assert.Equal(a, await PackageMerger.MergeAsync(await Plan(a), Root));
    }

    [Fact]
    public async Task 壊れたファイルは名前つきで失敗する()
    {
        var text = Path.Combine(Root, "text.unitypackage");
        File.WriteAllText(text, "これはパッケージではない");
        var ex = await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(text));
        Assert.Contains("text.unitypackage", ex.Message);
    }

    [Fact]
    public async Task 途中で切れたファイルは失敗する()
    {
        var noise = Convert.ToBase64String(new Random(1).GetItems(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(), 200_000));
        var full = MakePackage("full.unitypackage", (1, "Assets/a.bin", noise), (2, "Assets/b.bin", noise + "2"));
        var bytes = File.ReadAllBytes(full);
        foreach (var ratio in new[] { 0.3, 0.6, 0.9 })
        {
            var cut = Path.Combine(Root, "cut.unitypackage");
            File.WriteAllBytes(cut, bytes[..(int)(bytes.Length * ratio)]);
            await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(cut));
        }
    }

    [Theory]
    [InlineData("Assets/../../evil.cs")]
    [InlineData("/etc/evil")]
    [InlineData("C:/evil")]
    public async Task プロジェクト外を指す保存先は拒否する(string path) =>
        await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(MakePackage("e.unitypackage", (1, path, "x"))));

    /// <summary>項目の名前と中身をそのまま書く。Unityが作らない形を試すため。</summary>
    private string MakeRaw(string name, params (string Entry, string Text)[] entries)
    {
        var file = Path.Combine(Root, name);
        using var tar = new TarWriter(new GZipStream(File.Create(file), CompressionLevel.Fastest), TarEntryFormat.Gnu);
        foreach (var (entry, text) in entries)
            tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, entry) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        return file;
    }

    [Theory]
    [InlineData("{0}/pathname", "{0}/pathname")]
    [InlineData("{0}/pathname", "./{0}/pathname")]
    [InlineData("{0}/pathname", "{0}/PATHNAME")]
    [InlineData("././{0}/pathname", "{1}/pathname")]
    [InlineData("x/../{0}/pathname", "{1}/pathname")]
    [InlineData("{0}//pathname", "{1}/pathname")]
    public async Task 検査をすり抜ける項目があれば拒否する(string evil, string good)
    {
        string Name(string format) => string.Format(format, FakeGuid(1), FakeGuid(2));
        var file = MakeRaw("e.unitypackage", (Name(evil), "../../evil.cs"), (Name(good), "Assets/ok.png"));
        await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(file));
    }

    [Fact]
    public async Task アイコンなどGUIDフォルダの外の項目は無視する()
    {
        var p = await PackageReader.ReadAsync(MakeRaw("a.unitypackage", (".icon.png", "x"), ("./.icon.png", "x"), (FakeGuid(1) + "/pathname", "Assets/A"), (FakeGuid(1) + "/preview.png", "x")));
        Assert.Equal("Assets/A", Assert.Single(p.Assets).Path);
    }

    [Fact]
    public async Task リンクの項目があれば拒否する()
    {
        var file = Path.Combine(Root, "l.unitypackage");
        using (var tar = new TarWriter(new GZipStream(File.Create(file), CompressionLevel.Fastest), TarEntryFormat.Gnu))
        {
            tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, FakeGuid(1) + "/pathname") { DataStream = new MemoryStream("Assets/a"u8.ToArray()) });
            tar.WriteEntry(new GnuTarEntry(TarEntryType.SymbolicLink, FakeGuid(1) + "/asset") { LinkName = "/etc/passwd" });
        }
        await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(file));
    }

    [Fact]
    public async Task 項目の名前が長すぎれば読み切らずに拒否する()
    {
        var file = Path.Combine(Root, "long.unitypackage");
        using (var gzip = new GZipStream(File.Create(file), CompressionLevel.Fastest))
        {
            // GNU形式の長い名前。TarWriterでは作れないため、見出しを直接書く
            var header = new byte[512];
            Encoding.ASCII.GetBytes("././@LongLink").CopyTo(header, 0);
            Encoding.ASCII.GetBytes("0000644\00000000\00000000\0").CopyTo(header, 100);
            Encoding.ASCII.GetBytes("01000000000\000000000000\0        L").CopyTo(header, 124); // 128MB
            Encoding.ASCII.GetBytes("ustar  ").CopyTo(header, 257);
            Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(b => b), 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
            gzip.Write(header);
            var name = new byte[1 << 20];
            Array.Fill(name, (byte)'a');
            for (var i = 0; i < 128; i++) gzip.Write(name);
        }
        var ex = await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(file));
        Assert.Contains("too large", ex.InnerException!.Message);
    }

    [Fact]
    public async Task 古い形式のフォルダの項目は読み飛ばす()
    {
        var file = Path.Combine(Root, "old.unitypackage");
        using (var tar = new TarWriter(new GZipStream(File.Create(file), CompressionLevel.Fastest), TarEntryFormat.V7))
        {
            tar.WriteEntry(new V7TarEntry(TarEntryType.V7RegularFile, FakeGuid(1) + "/"));
            foreach (var (name, text) in new[] { ("asset", "a"), ("asset.meta", "m"), ("pathname", "Assets/a.png") })
                tar.WriteEntry(new V7TarEntry(TarEntryType.V7RegularFile, $"{FakeGuid(1)}/{name}") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        }
        Assert.Equal("Assets/a.png", Assert.Single((await PackageReader.ReadAsync(file)).Assets).Path);
    }

    [Fact]
    public async Task 保存先が長すぎれば読まずに拒否する()
    {
        var file = MakeRaw("long.unitypackage", (FakeGuid(1) + "/pathname", new string('a', 70_000)));
        await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(file));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(200_000)]
    public async Task 中身が化けたファイルは失敗する(int size)
    {
        // 圧縮しないgzipにして、展開はできるがCRCだけが合わない状態を作る
        var file = Path.Combine(Root, "crc.unitypackage");
        using (var tar = new TarWriter(new GZipStream(File.Create(file), CompressionLevel.NoCompression), TarEntryFormat.Gnu))
        {
            tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, FakeGuid(1) + "/asset") { DataStream = new MemoryStream(Encoding.ASCII.GetBytes(new string('z', size))) });
            tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, FakeGuid(1) + "/pathname") { DataStream = new MemoryStream("Assets/a"u8.ToArray()) });
        }
        Assert.Single((await PackageReader.ReadAsync(file)).Assets);

        var bytes = File.ReadAllBytes(file);
        bytes[Array.IndexOf(bytes, (byte)'z')] = (byte)'y';
        File.WriteAllBytes(file, bytes);
        await Assert.ThrowsAsync<PackageException>(() => PackageReader.ReadAsync(file));
    }

    [Fact]
    public async Task tarに書けない名前の項目は理由を示して結合を中止する()
    {
        var a = MakeRaw("a.unitypackage", (FakeGuid(1) + "/pathname", "Assets/a"), (FakeGuid(1) + "/" + new string('n', 120), "x"));
        var plan = await Plan(a, MakePackage("b.unitypackage", (2, "Assets/b", "b")));
        var output = Path.Combine(Root, "out");
        await Assert.ThrowsAsync<PackageException>(() => PackageMerger.MergeAsync(plan, output));
        Assert.Empty(Directory.GetFiles(output));
    }

    [Fact]
    public async Task 一件だけでも確認後の変更や削除に気付く()
    {
        var a = MakePackage("a.unitypackage", (1, "Assets/a.png", "a"));
        var plan = await Plan(a);
        File.AppendAllText(a, "x");
        Assert.Contains("変更", (await Assert.ThrowsAsync<PackageException>(() => PackageMerger.MergeAsync(plan, Root))).Message);
        File.Delete(a);
        Assert.Contains("見つかりません", (await Assert.ThrowsAsync<PackageException>(() => PackageMerger.MergeAsync(plan, Root))).Message);
    }

    [Fact]
    public async Task スクリプトと設定を含むパッケージを知らせる()
    {
        var plan = await Plan(
            MakePackage("a.unitypackage", (1, "Assets/a.png", "a"), (2, "Assets/x.cs", null)),
            MakePackage("b.unitypackage", (3, "Assets/Editor/b.CS", "b"), (4, "Assets/b.dll", "b"), (5, "ProjectSettings/TagManager.asset", "b")));
        Assert.Equal([new PackageNotice("b.unitypackage", 2, 1)], plan.Notices);
    }

    [Fact]
    public async Task 確認後に変更されたら中止し途中のファイルを残さない()
    {
        var a = MakePackage("a.unitypackage", (1, "Assets/a.png", "a"));
        var plan = await Plan(a, MakePackage("b.unitypackage", (2, "Assets/b.png", "b")));
        File.AppendAllText(a, "x");
        var output = Path.Combine(Root, "out");
        await Assert.ThrowsAsync<PackageException>(() => PackageMerger.MergeAsync(plan, output));
        Assert.Empty(Directory.GetFiles(output));
    }

    [Fact]
    public void 古い結合ファイルだけを消す()
    {
        string[] names = ["merged-old.unitypackage", "merged-new.unitypackage", "other.unitypackage"];
        foreach (var n in names) File.WriteAllText(Path.Combine(Root, n), "");
        foreach (var n in new[] { names[0], names[2] }) File.SetLastWriteTimeUtc(Path.Combine(Root, n), DateTime.UtcNow.AddDays(-2));
        PackageMerger.DeleteOld(Root);
        Assert.Equal([names[1], names[2]], Directory.GetFiles(Root).Select(Path.GetFileName).Order());
    }
}
