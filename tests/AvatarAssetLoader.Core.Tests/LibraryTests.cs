using System.IO.Compression;
using System.Text;
using AvatarAssetLoader.Core.Library;

namespace AvatarAssetLoader.Core.Tests;

public class LibraryTests : TempFolder
{
    private readonly Lazy<AssetLibrary> _library;
    private AssetLibrary Library => _library.Value;
    private string Data => Path.Combine(Root, "data");

    public LibraryTests() => _library = new(() => new AssetLibrary(Data));

    protected override void BeforeDelete()
    {
        if (_library.IsValueCreated) Library.Dispose();
    }

    private static AssetInfo Info(string title, string category = "衣装") => new() { Title = title, Category = category };

    private string Write(string relative, string text = "x")
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Zip(string name, Encoding encoding, params (string Name, string Text)[] files)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create, false, encoding);
        foreach (var (entry, text) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return path;
    }

    private async Task<string[]> Files(Asset asset) => (await Library.Files.ListAsync(asset)).Select(f => f.RelativePath.Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
    private string[] Managed => Directory.Exists(Path.Combine(Data, "assets")) ? Directory.GetFileSystemEntries(Path.Combine(Data, "assets")) : [];

    // ---- 統合

    private static Task<bool> Unexpected(IReadOnlyList<string> files, CancellationToken ct) => throw new InvalidOperationException(string.Join("、", files));

    private async Task<Asset> RegisterCoat() =>
        (await Library.RegisterAsync(Zip("coat.zip", Encoding.UTF8, ("PC/coat.unitypackage", "古い"), ("PC/hat.unitypackage", "帽子"), ("readme.txt", "1")), StorageMode.Copy,
            new AssetInfo { Title = "コート", Category = "衣装", Memo = "メモ", Tags = ["雨"], Avatars = ["ミナト"] })).Asset;

    [Fact]
    public async Task 統合時は取り込み元の名前でフォルダを作成し_対応アバターとタグは重複を除いて追加する()
    {
        var asset = await RegisterCoat();
        var added = Zip("coat_v2.zip", Encoding.UTF8, ("PC/hat.unitypackage", "帽子"), ("Quest/coat_quest.unitypackage", "Q"), ("readme.txt", "2"));
        var result = await Library.MergeAsync(asset, added, ["ミナト", "ハル"], ["雨", "冬"], Unexpected);
        Assert.Equal((2, 0, 0, 1), (result.Added, result.Overwritten, result.Skipped, result.Same)); // 名前と内容が同じhat.unitypackageは確認せずに除外する
        Assert.Equal(["PC/coat.unitypackage", "PC/hat.unitypackage", "coat_v2/Quest/coat_quest.unitypackage", "coat_v2/readme.txt", "readme.txt"], await Files(asset));
        var info = Assert.Single(Library.Store.GetAssets()).Info;
        Assert.Equal(("コート", "メモ"), (info.Title, info.Memo));
        Assert.Equal(["雨", "冬"], info.Tags);
        Assert.Equal(["ハル", "ミナト"], info.Avatars.Order());
        Assert.Single(Managed);
        Assert.True(File.Exists(added));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 統合先に同名で内容の異なるunitypackageがある場合は_選択に応じて上書きの有無が決まる(bool overwrite)
    {
        var asset = await RegisterCoat();
        IReadOnlyList<string> asked = [];
        var result = await Library.MergeAsync(asset, Zip("v2.zip", Encoding.UTF8, ("COAT.unitypackage", "新しい"), ("b.txt", "b")), [], [], (files, _) => { asked = files; return Task.FromResult(overwrite); });
        Assert.Equal([Path.Combine("PC", "coat.unitypackage")], asked);
        Assert.Equal(overwrite ? (2, 1, 0) : (1, 0, 1), (result.Added, result.Overwritten, result.Skipped));
        Assert.Equal(overwrite ? ["PC/hat.unitypackage", "readme.txt", "v2/COAT.unitypackage", "v2/b.txt"] : ["PC/coat.unitypackage", "PC/hat.unitypackage", "readme.txt", "v2/b.txt"], await Files(asset));
        Assert.Single(Managed);
    }

    [Fact]
    public async Task 上書きの確認では既存のファイルを名前順に渡す()
    {
        string[] names = ["e", "B", "d", "a", "C"];
        var asset = (await Library.RegisterAsync(Zip("v1.zip", Encoding.UTF8, [.. names.Select(n => ($"{n}.unitypackage", "古い"))]), StorageMode.Copy, Info("コート"))).Asset;
        IReadOnlyList<string> asked = [];
        await Library.MergeAsync(asset, Zip("v2.zip", Encoding.UTF8, [.. names.Select(n => ($"{n}.unitypackage", "新しい"))]), [], [], (files, _) => { asked = files; return Task.FromResult(true); });
        Assert.Equal(["a", "B", "C", "d", "e"], asked.Select(Path.GetFileNameWithoutExtension));
    }

    [Fact]
    public async Task 統合を中止した場合や統合に失敗した場合は元のファイルが残る()
    {
        var asset = await RegisterCoat();
        var before = await Files(asset);
        var added = Zip("v2.zip", Encoding.UTF8, ("coat.unitypackage", "新しい"));
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Library.MergeAsync(asset, added, [], [], (_, ct) => { cts.Cancel(); return Task.FromResult(true); }, null, cts.Token));
        await Assert.ThrowsAsync<LibraryException>(() => Library.MergeAsync(asset, added, [], [], (_, _) => Task.FromResult(false))); // 追加対象のファイルがない
        await Assert.ThrowsAsync<InvalidOperationException>(() => Library.Files.AddAsync(asset, added, (_, _) => Task.FromResult(true), () => throw new InvalidOperationException()));
        Assert.Equal(before, await Files(asset));
        Assert.Equal("古い", File.ReadAllText(Path.Combine(Library.Files.GetRoot(asset), "PC", "coat.unitypackage")));
        Assert.Single(Managed);
    }

    // ---- 保存

    [Fact]
    public async Task 全項目を保存して開き直しても同じ内容になる()
    {
        var info = new AssetInfo { Title = "レイン'コート", Shop = "見本", Category = "衣装", BoothId = 1234567, Memo = "1行目\n2行目", Tags = ["雨", "PC"], Avatars = ["ミナト", "ユズ"] };
        await Library.RegisterAsync(Write("src/a.png"), StorageMode.Copy, info);
        Library.Dispose();

        using var reopened = new AssetLibrary(Data);
        var saved = Assert.Single(reopened.Store.GetAssets());
        Assert.Equivalent(info, saved.Info, strict: true);
        Assert.Equal(["ミナト", "ユズ"], reopened.Store.GetAvatars().Select(a => a.Name));
    }

    [Fact]
    public async Task アバターの改名は衣装にも反映され削除しても名前は残る()
    {
        var (clothes, _) = await Library.RegisterAsync(Write("a.png"), StorageMode.Copy, Info("服") with { Avatars = ["ミナト"] });
        var (avatar, _) = await Library.RegisterAsync(Write("b.png"), StorageMode.Copy, Info("体", "アバター") with { AvatarName = "ミナト" });
        Assert.Equal(avatar.Id, Assert.Single(Library.Store.GetAvatars()).AssetId);

        Library.Store.Update(avatar.Id, avatar.Info with { AvatarName = "ミナト改" });
        Assert.Equal(["ミナト改"], Library.Store.GetAssets().Single(a => a.Id == clothes.Id).Info.Avatars);

        await Library.Delete(avatar);
        Assert.Equal(["ミナト改"], Assert.Single(Library.Store.GetAssets()).Info.Avatars);
        Assert.Null(Assert.Single(Library.Store.GetAvatars()).AssetId);
    }

    [Fact]
    public async Task 名前だけ登録済みのアバターへ改名すると衣装の対応も引き継ぐ()
    {
        var (a, _) = await Library.RegisterAsync(Write("a.png"), StorageMode.Copy, Info("服A") with { Avatars = ["ミナト"] });
        await Library.RegisterAsync(Write("b.png"), StorageMode.Copy, Info("服B") with { Avatars = ["ミナト改"] });
        await Library.RegisterAsync(Write("c.png"), StorageMode.Copy, Info("服C") with { Avatars = ["ミナト", "ミナト改"] });
        var (avatar, _) = await Library.RegisterAsync(Write("d.png"), StorageMode.Copy, Info("体", "アバター") with { AvatarName = "ミナト" });

        Library.Store.Update(avatar.Id, avatar.Info with { AvatarName = "ミナト改" });

        Assert.All(Library.Store.GetAssets().Where(x => x.Id != avatar.Id), x => Assert.Equal(["ミナト改"], x.Info.Avatars));
        Assert.Equal(avatar.Id, Assert.Single(Library.Store.GetAvatars()).AssetId);
    }

    [Fact]
    public async Task 登録済みのアバター名は使えず取り込んだファイルも残さない()
    {
        await Library.RegisterAsync(Write("a.png"), StorageMode.Copy, Info("1", "アバター") with { AvatarName = "ミナト" });
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Write("b.png"), StorageMode.Copy, Info("2", "アバター") with { AvatarName = "ミナト" }));
        Assert.Single(Library.Store.GetAssets());
        Assert.Single(Managed);
    }

    [Fact]
    public async Task カテゴリを追加して使える()
    {
        Library.Store.AddCategory("シェーダー");
        Library.Store.AddCategory("シェーダー");
        Assert.Equal("シェーダー", Library.Store.GetCategories()[^1]);
        Assert.Equal(9, Library.Store.GetCategories().Count);
        var (asset, _) = await Library.RegisterAsync(Write("a.png"), StorageMode.Copy, Info("a", "シェーダー"));
        Library.Store.Update(asset.Id, Info("b") with { Tags = ["t"] });
        Assert.Equal(("b", "衣装", "t"), (Library.Store.GetAssets()[0].Info.Title, Library.Store.GetAssets()[0].Info.Category, Library.Store.GetAssets()[0].Info.Tags[0]));
    }

    // ---- 取り込み

    [Fact]
    public async Task フォルダをコピーし中のzipも展開して元は変えない()
    {
        Write("1234567_服/readme.txt");
        Zip("1234567_服/服.zip", Encoding.UTF8, ("服/a.unitypackage", "p"), ("inner.txt", "i"));
        var (asset, warnings) = await Library.RegisterAsync(Path.Combine(Root, "1234567_服"), StorageMode.Copy, Info("服"));
        Assert.Empty(warnings);
        Assert.Equal(["readme.txt", "服/inner.txt", "服/服/a.unitypackage"], await Files(asset));
        Assert.True(File.Exists(Path.Combine(Root, "1234567_服", "服.zip")));
        Assert.True((await Library.Files.ListAsync(asset))[0].IsPackage);
    }

    [Fact]
    public async Task ShiftJISのzipも文字化けしない()
    {
        var sjis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
        var (asset, _) = await Library.RegisterAsync(Zip("s.zip", sjis, ("衣装/表示ソ.txt", "x"), ("__MACOSX/a", "x"), ("衣装/.DS_Store", "x")), StorageMode.Copy, Info("s"));
        Assert.Equal(["衣装/表示ソ.txt"], await Files(asset));
    }

    [Theory]
    [InlineData("sample.7z")]
    [InlineData("sample.rar")]
    [InlineData("sample-solid.rar")]
    [InlineData("sample.zip")]
    public async Task 各形式を展開できる(string file)
    {
        var (asset, _) = await Library.RegisterAsync(Path.Combine(AppContext.BaseDirectory, "Data", file), StorageMode.Copy, Info(file));
        Assert.Equal(["衣装/b.txt", "衣装/日本語 名.txt"], await Files(asset));
        var text = await File.ReadAllTextAsync((await Library.Files.ListAsync(asset)).Single(f => f.Name == "日本語 名.txt").FullPath);
        Assert.Equal("こんにちは\n", text);
    }

    [Theory]
    [InlineData("password.7z")]
    [InlineData("password.rar")]
    [InlineData("password-header.rar")]
    [InlineData("password-header.7z")]
    [InlineData("password.zip")]
    public async Task パスワード付きは登録せず跡も残さない(string file)
    {
        var ex = await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Path.Combine(AppContext.BaseDirectory, "Data", file), StorageMode.Copy, Info(file)));
        Assert.Contains("パスワード", ex.Message);
        Assert.Empty(Library.Store.GetAssets());
        Assert.Empty(Managed);
    }

    [Fact]
    public async Task フォルダ内の展開できないzipはそのまま残して知らせる()
    {
        Write("f/broken.zip", "これはzipではない");
        var (asset, warnings) = await Library.RegisterAsync(Path.Combine(Root, "f"), StorageMode.Copy, Info("f"));
        Assert.Contains("broken.zip", Assert.Single(warnings));
        Assert.Equal(["broken.zip"], await Files(asset));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    public async Task 展開先の外を指すzipは中止する(string entry)
    {
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Zip("e.zip", Encoding.UTF8, ("ok.txt", "x"), (entry, "x")), StorageMode.Copy, Info("e")));
        Assert.Empty(Managed);
        Assert.Empty(Directory.GetFiles(Root, "evil.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task フォルダ内のzipが展開先の外を指していても登録全体を中止する()
    {
        Write("f/ok.txt");
        Zip("f/e.zip", Encoding.UTF8, ("../evil.txt", "x"));
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Path.Combine(Root, "f"), StorageMode.Copy, Info("f")));
        Assert.Empty(Managed);
        Assert.Empty(Library.Store.GetAssets());
    }

    [Fact]
    public async Task 上限の段を超えた圧縮ファイルは残して知らせる()
    {
        Zip("f/n5.zip", Encoding.UTF8, ("a.txt", "a"));
        foreach (var i in Enumerable.Range(1, 4).Reverse())
        {
            using (var zip = new ZipArchive(File.Create(Path.Combine(Root, "f", $"n{i}.zip")), ZipArchiveMode.Create)) zip.CreateEntryFromFile(Path.Combine(Root, "f", $"n{i + 1}.zip"), $"n{i + 1}.zip");
            File.Delete(Path.Combine(Root, "f", $"n{i + 1}.zip"));
        }
        var (asset, warnings) = await Library.RegisterAsync(Path.Combine(Root, "f"), StorageMode.Copy, Info("f"));
        Assert.Contains("n4.zip", Assert.Single(warnings));
        Assert.Equal(["n1/n2/n3/n4.zip"], await Files(asset));
    }

    [Fact]
    public async Task Windowsで使えない名前は置き換え同名は番号を付ける()
    {
        var (asset, _) = await Library.RegisterAsync(Zip("n.zip", Encoding.UTF8, ("a?.txt", "1"), ("a*.txt", "2"), ("CON.txt", "3"), ("/abs. /c.txt", "4")), StorageMode.Copy, Info("n"));
        Assert.Equal(["_CON.txt", "a_ (2).txt", "a_.txt", "abs/c.txt"], await Files(asset));
    }

    [Fact]
    public async Task 空のフォルダと管理フォルダは登録できない()
    {
        Directory.CreateDirectory(Path.Combine(Root, "empty"));
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Path.Combine(Root, "empty"), StorageMode.Copy, Info("e")));
        Write("x/a.txt");
        await Library.RegisterAsync(Path.Combine(Root, "x"), StorageMode.Copy, Info("x"));
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Data, StorageMode.Copy, Info("d")));
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Managed[0], StorageMode.Copy, Info("d")));
        Assert.Single(Managed);
    }

    [Fact]
    public async Task 途中で取り消すと跡を残さない()
    {
        foreach (var i in Enumerable.Range(0, 20)) Write($"many/{i}.txt");
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Library.RegisterAsync(Path.Combine(Root, "many"), StorageMode.Copy, Info("m"), new Immediate(cts.Cancel), cts.Token));
        Assert.Empty(Managed);
        Assert.Empty(Library.Store.GetAssets());
    }

    // ---- 壊れた圧縮ファイル

    private static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "Data", file);

    private string Damaged(string name, byte[] bytes)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Theory]
    [InlineData("sample.rar")]
    [InlineData("sample-solid.rar")]
    [InlineData("sample.7z")]
    public async Task 見出しが壊れていても想定外の例外にならない(string file)
    {
        var original = File.ReadAllBytes(Sample(file));
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var bytes = original.ToArray();
            for (var i = 0; i < 4; i++) bytes[random.Next(8, bytes.Length)] = (byte)random.Next(256);
            var path = Damaged($"broken/{seed}{Path.GetExtension(file)}", bytes);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ex = await Record.ExceptionAsync(() => Task.Run(() => ArchiveExtractor.Extract(path, Path.Combine(Root, "out", seed.ToString()), _ => { }, cts.Token)));
            Assert.True(ex is null or LibraryException or IOException, $"seed {seed}: {ex}");
        }
    }

    // 一覧に書かれた、展開後の大きさ（各見出しの24バイト目から4バイト）を書き換える
    private static byte[] WithSize(string zip, uint size)
    {
        var bytes = File.ReadAllBytes(zip);
        for (var i = 0; i < bytes.Length - 28; i++)
            if (bytes.AsSpan(i, 4).SequenceEqual("PK\u0001\u0002"u8)) BitConverter.TryWriteBytes(bytes.AsSpan(i + 24, 4), size);
        return bytes;
    }

    [Theory]
    [InlineData(10u)]
    [InlineData(5_000_000u)]
    public async Task 書かれた大きさと中身が違うzipは展開しない(uint size)
    {
        var zip = Zip("z.zip", Encoding.UTF8, ("a.txt", string.Concat(Enumerable.Range(0, 400_000)))); // 2,288,890バイト
        ArchiveExtractor.Extract(zip, Path.Combine(Root, "ok"), _ => { }, default);
        Assert.Equal(string.Concat(Enumerable.Range(0, 400_000)), File.ReadAllText(Path.Combine(Root, "ok", "a.txt")));

        var bytes = WithSize(zip, size);
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Damaged("z.zip", bytes), StorageMode.Copy, Info("z")));
        Assert.Empty(Managed);

        Damaged("f/z.zip", bytes);
        var (asset, warnings) = await Library.RegisterAsync(Path.Combine(Root, "f"), StorageMode.Copy, Info("f"));
        Assert.Contains("z.zip", Assert.Single(warnings));
        Assert.Equal(["z.zip"], await Files(asset));
    }

    [Theory]
    [InlineData("sample.zip")]
    [InlineData("sample.rar")]
    [InlineData("sample-solid.rar")]
    [InlineData("sample.7z")]
    public async Task 一部が化けたときに中身の違うファイルを登録しない(string file)
    {
        string Contents(string folder) => string.Join("|", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => Convert.ToHexString(File.ReadAllBytes(f))));
        ArchiveExtractor.Extract(Sample(file), Path.Combine(Root, "ok"), _ => { }, default);
        var expected = Contents(Path.Combine(Root, "ok"));

        var original = File.ReadAllBytes(Sample(file));
        var rejected = 0;
        for (var i = 0; i < original.Length; i++)
        {
            var bytes = original.ToArray();
            bytes[i] ^= 1;
            var folder = Path.Combine(Root, "out", i.ToString());
            var path = Damaged($"flip/{i}{Path.GetExtension(file)}", bytes);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ex = await Record.ExceptionAsync(() => Task.Run(() => ArchiveExtractor.Extract(path, folder, _ => { }, cts.Token)));
            if (ex is not null) rejected++;
            // 名前の一覧が化けて項目が減ることはあるが、出てきたファイルの中身は必ず元と同じ
            else Assert.All(Contents(folder).Split('|', StringSplitOptions.RemoveEmptyEntries), c => Assert.Contains(c, expected));
        }
        Assert.True(rejected > 0);
    }

    [Fact]
    public async Task 展開の処理が終わらなくても取り消せる()
    {
        using var cts = new CancellationTokenSource();
        using var never = new ManualResetEventSlim();
        cts.CancelAfter(200);
        try
        {
            var task = Task.Run(() => ArchiveExtractor.Extract(Sample("sample.zip"), Path.Combine(Root, "out"), _ =>
            {
                never.Wait();
                cts.Token.ThrowIfCancellationRequested(); // 続けて書き込むと、テスト後のフォルダの削除とぶつかる
            }, cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            never.Set();
        }
    }

    [Fact]
    public async Task 作れない名前を含むzipがあってもほかのファイルと一緒に登録できる()
    {
        Write("f/ok.txt");
        Zip("f/long.zip", Encoding.UTF8, (new string('x', 300) + ".txt", "1"), (new string('x', 300) + "2.txt", "2"));
        Zip("f/same.zip", Encoding.UTF8, ("a", "1"), ("a./b.txt", "2"), ("a./c.txt", "3"));
        var (asset, warnings) = await Library.RegisterAsync(Path.Combine(Root, "f"), StorageMode.Copy, Info("f"));
        Assert.Empty(warnings);
        var name = new string('x', 236);
        Assert.Equal([$"long/{name} (2).txt", $"long/{name}.txt", "ok.txt", "same/a", "same/a (2)/b.txt", "same/a (2)/c.txt"], await Files(asset));
    }

    [Theory]
    [InlineData(@"\\server\share\AvatarAssetLoader\assets")]
    [InlineData("//server/share/assets")]
    public void 空き容量を調べられない場所では不明として扱う(string folder) => Assert.Null(ArchiveExtractor.GetFreeSpace(folder));

    // ---- 参照と削除

    [Fact]
    public async Task 参照は複製せず削除しても元のファイルは残る()
    {
        var file = Write("ref/a.unitypackage");
        var (asset, _) = await Library.RegisterAsync(Path.GetDirectoryName(file)!, StorageMode.Reference, Info("r"));
        Assert.Empty(Managed);
        Assert.Equal(["a.unitypackage"], await Files(asset));

        Directory.Move(Path.Combine(Root, "ref"), Path.Combine(Root, "moved"));
        Assert.False(Library.Files.Exists(asset));
        Library.Store.SetReferencePath(asset.Id, Path.Combine(Root, "moved"));
        asset = Assert.Single(Library.Store.GetAssets());
        Assert.True(Library.Files.Exists(asset));

        await Library.Delete(asset);
        Assert.Empty(Library.Store.GetAssets());
        Assert.True(File.Exists(Path.Combine(Root, "moved", "a.unitypackage")));
        await Assert.ThrowsAsync<LibraryException>(() => Library.RegisterAsync(Zip("z.zip", Encoding.UTF8, ("a", "a")), StorageMode.Reference, Info("z")));
    }

    [Fact]
    public async Task 削除は対象の複製だけを消す()
    {
        var source = Write("a.png");
        File.SetAttributes(source, FileAttributes.ReadOnly);
        var (a, _) = await Library.RegisterAsync(source, StorageMode.Copy, Info("a"));
        var (b, _) = await Library.RegisterAsync(source, StorageMode.Copy, Info("b"));
        await Library.Delete(a);
        Assert.True(File.Exists(source));
        Assert.Equal(b.Id, Assert.Single(Library.Store.GetAssets()).Id);
        Assert.True(Library.Files.Exists(b));
        File.SetAttributes(source, FileAttributes.Normal);
    }

    private sealed class Immediate(Action action) : IProgress<string>
    {
        public void Report(string value) => action();
    }
}
