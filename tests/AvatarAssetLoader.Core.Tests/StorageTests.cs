using AvatarAssetLoader.Core.Library;

namespace AvatarAssetLoader.Core.Tests;

public class StorageTests : TempFolder
{
    private AssetLibrary _library;
    private string Data => Path.Combine(Root, "data");
    private string Old => Path.Combine(Data, "assets");
    private string New => AssetFolderMover.TargetIn(Path.Combine(Root, "drive"));

    public StorageTests() => _library = new AssetLibrary(Path.Combine(Root, "data"));

    protected override void BeforeDelete()
    {
        _library.Dispose();
        // Windowsでは、読み取り専用のファイルが残っていると、後片付けで消せない
        var kept = Path.Combine(Root, "outside", "keep.txt");
        if (File.Exists(kept)) File.SetAttributes(kept, FileAttributes.Normal);
    }

    private async Task<Asset> Register(string name, StorageMode mode = StorageMode.Copy)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, "src", name)).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "中"));
        File.WriteAllText(Path.Combine(folder, "中", "a.txt"), name);
        File.WriteAllText(Path.Combine(folder, "空.txt"), "");
        return (await _library.RegisterAsync(folder, mode, new AssetInfo { Title = name, Category = "衣装" })).Asset;
    }

    private void Reopen()
    {
        _library.Dispose();
        _library = new AssetLibrary(Data);
    }

    private string[] Leftovers => Directory.Exists(Path.Combine(Root, "drive")) ? Directory.GetFiles(Path.Combine(Root, "drive"), "*", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task 移すと新しい場所を使い_開き直しても続く()
    {
        var asset = await Register("コート");
        var reference = await Register("参照", StorageMode.Reference);
        var time = File.GetLastWriteTimeUtc(Path.Combine(Old, asset.Id.ToString(), "中", "a.txt"));

        var moved = await _library.MoveFilesAsync(New);
        Assert.Equal(2, moved.Count);
        Reopen();
        Assert.Equal(New, _library.Files.Folder);
        var files = await _library.Files.ListAsync(asset);
        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.StartsWith(New, f.FullPath));
        Assert.Equal("コート", File.ReadAllText(files.Single(f => f.Name == "a.txt").FullPath));
        Assert.Equal(time, File.GetLastWriteTimeUtc(files.Single(f => f.Name == "a.txt").FullPath));
        Assert.Equal(2, (await _library.Files.ListAsync(reference)).Count);
        Assert.Equal(2, Directory.GetFiles(Old, "*", SearchOption.AllDirectories).Length); // 元はまだ残る

        await Register("帽子");
        Assert.Single(Directory.GetDirectories(Old));
        Assert.Equal(2, Directory.GetDirectories(New).Length);
    }

    /// <summary>実機確認表の93。Windowsが自分のPCに用意している共有（<c>\\localhost\C$</c>）を、ネットワーク上の場所の代わりに使う。</summary>
    [Fact]
    public async Task ネットワーク上の場所にも_フォルダと圧縮ファイルを登録できる()
    {
        if (!OperatingSystem.IsWindows()) return;
        var share = $@"\\localhost\{Root[0]}$\{Path.GetRelativePath(Path.GetPathRoot(Root)!, Root)}";
        if (!Directory.Exists(share) && Environment.GetEnvironmentVariable("CI") is null) return; // 共有を使うには管理者の権限がいる

        var before = await Register("コート");
        var target = AssetFolderMover.TargetIn(Path.Combine(share, "drive"));
        Assert.Null(ArchiveExtractor.GetFreeSpace(target));
        await _library.MoveFilesAsync(target);
        Reopen();
        Assert.Equal(target, _library.Files.Folder);

        var folder = await Register("帽子");
        var zip = Path.Combine(Root, "靴.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(Root, "src", "帽子"), zip);
        var (archive, warnings) = await _library.RegisterAsync(zip, StorageMode.Copy, new AssetInfo { Title = "靴", Category = "衣装" });
        Assert.Empty(warnings);

        foreach (var (asset, text) in new[] { (before, "コート"), (folder, "帽子"), (archive, "帽子") })
        {
            var files = await _library.Files.ListAsync(asset);
            Assert.Equal(2, files.Count);
            Assert.All(files, f => Assert.StartsWith(@"\\localhost\", f.FullPath));
            Assert.Equal(text, File.ReadAllText(files.Single(f => f.Name == "a.txt").FullPath));
        }

        await _library.Delete(folder);
        await _library.Delete(archive);
        Assert.Equal(2, Leftovers.Length); // 移したコートだけが残る
    }

    [Fact]
    public async Task 元の削除は_コピー後に変わったものと増えたものを残す()
    {
        var a = await Register("A");
        await Register("B");
        var moved = await _library.MoveFilesAsync(New);
        File.WriteAllText(Path.Combine(Old, a.Id.ToString(), "中", "a.txt"), "書き換え");
        File.WriteAllText(Path.Combine(Old, "追加.txt"), "x");

        Assert.Equal(2, await AssetFolderMover.DeleteOldAsync(Old, moved));
        Assert.Equal(["a.txt", "追加.txt"], Directory.GetFiles(Old, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(4, Directory.GetFiles(New, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task 読み取り専用も移して_元をすべて消せる()
    {
        var asset = await Register("A");
        File.SetAttributes(Path.Combine(Old, asset.Id.ToString(), "空.txt"), FileAttributes.ReadOnly);
        var moved = await _library.MoveFilesAsync(New);
        Assert.Equal(0, await AssetFolderMover.DeleteOldAsync(Old, moved));
        Assert.False(Directory.Exists(Old));
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
    }

    [Fact]
    public async Task 取り消すと元のままで_コピーした分は残らない()
    {
        var asset = await Register("A");
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _library.MoveFilesAsync(New, new Immediate(_ => cts.Cancel()), cts.Token));
        Assert.Equal(Old, _library.Files.Folder);
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
        Assert.Empty(Leftovers);
        Reopen();
        Assert.Equal(Old, _library.Files.Folder);
    }

    [Fact]
    public async Task コピー中に変わったら中止する()
    {
        var asset = await Register("A");
        var file = Path.Combine(Old, asset.Id.ToString(), "中", "a.txt");
        // 進み具合の通知は対象ファイルの情報を読んだ後に届くため、その時点で書き換える
        var progress = new Immediate(p => { if (p.FileName == "a.txt") File.WriteAllText(file, "書き換え後の内容"); });
        Assert.Contains("変更されました", (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New, progress))).Message);
        Assert.Empty(Leftovers);
        Assert.Equal(Old, _library.Files.Folder);
    }

    [Fact]
    public async Task 使えない移動先は理由を示す()
    {
        await Register("A");
        Assert.Contains("重なって", AssetFolderMover.Check(Old, Old));
        Assert.Contains("重なって", AssetFolderMover.Check(Old, AssetFolderMover.TargetIn(Old)));
        Directory.CreateDirectory(New);
        Assert.Null(AssetFolderMover.Check(Old, New));
        File.WriteAllText(Path.Combine(New, "x"), "x");
        Assert.Contains("すでにファイル", (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New))).Message);
        Assert.Equal(["x"], Directory.GetFiles(New).Select(Path.GetFileName));
    }

    [Fact]
    public async Task 途中で残ったコピーは次に移すとき作り直す()
    {
        await Register("A");
        var working = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(New)!, ".moving-assets")).FullName;
        File.WriteAllText(Path.Combine(working, "途中"), "x");
        await _library.MoveFilesAsync(New);
        Assert.False(Directory.Exists(working));
        Assert.Equal(2, Leftovers.Length);
    }

    [Fact]
    public async Task 元の場所へ戻せる_空でも移せる()
    {
        Assert.Empty(await _library.MoveFilesAsync(New));
        var asset = await Register("A");
        await _library.MoveFilesAsync(Old);
        Reopen();
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
        Assert.StartsWith(Old, _library.Files.GetRoot(asset));
    }

    [Fact]
    public async Task 元のフォルダが消えていたら_確認した場合だけ切り替える()
    {
        var asset = await Register("A");
        Directory.Move(Old, Old + "-外した");
        Assert.Contains("1件", (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New))).Message);
        Assert.Equal(Old, _library.Files.Folder);
        Assert.Empty(Leftovers);

        Assert.Empty(await _library.MoveFilesAsync(New, allowMissing: true));
        Reopen();
        Assert.Equal(New, _library.Files.Folder);
        Assert.Equal(asset.Id, Assert.Single(_library.Store.GetAssets()).Id);
        var added = await Register("B");
        Assert.Equal(2, (await _library.Files.ListAsync(added)).Count);
    }

    [Fact]
    public async Task ドライブが見つからなければ_確認しても切り替えない()
    {
        if (!OperatingSystem.IsWindows()) return; // Linuxには、つながっていないドライブがない
        await Register("A");
        var letter = Enumerable.Range('D', 23).Select(c => (char)c).First(c => !Directory.Exists($@"{c}:\"));
        var missing = $@"{letter}:\AvatarAssetLoader\assets";
        new StorageSettings { AssetsFolder = missing }.Save(Path.Combine(Data, "storage.json"));
        Reopen();
        Assert.False(_library.Files.IsDriveReady);
        Assert.Contains("ドライブ", (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New, allowMissing: true))).Message);
        Assert.Equal(missing, _library.Files.Folder);
        Assert.Empty(Leftovers);
    }

    [Fact]
    public async Task 設定を保存できなければ_コピーを消して元の場所を使い続ける()
    {
        var asset = await Register("A");
        var blocker = Directory.CreateDirectory(Path.Combine(Data, "storage.json")).FullName; // 同じ名前のフォルダがあると保存に失敗する
        await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New));
        Assert.Empty(Leftovers);
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);

        Directory.Delete(blocker);
        Assert.Equal(2, (await _library.MoveFilesAsync(New)).Count); // 原因を直せば、そのままやり直せる
    }

    [Fact]
    public void 設定が壊れていたら既定の場所で動かさない()
    {
        _library.Dispose();
        File.WriteAllText(Path.Combine(Data, "storage.json"), "{");
        Assert.Throws<LibraryException>(() => new AssetLibrary(Data));
    }

    [Fact]
    public void 設定の控えだけが残っていても既定の場所で動かさない()
    {
        _library.Dispose();
        var path = Path.Combine(Data, "storage.json");
        new StorageSettings { AssetsFolder = New }.Save(path);
        File.Delete(path);
        Assert.Contains("storage.json.bak", Assert.Throws<LibraryException>(() => new AssetLibrary(Data)).Message);
        File.Move(path + ".bak", path);
        Reopen();
        Assert.Equal(New, _library.Files.Folder);
    }

    [Fact]
    public async Task 削除している途中のフォルダは移動で読まない()
    {
        await Register("A");
        var link = Directory.CreateDirectory(Path.Combine(Old, ".deleting-x")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(link, "リンク"), Path.Combine(Root, "src")); // 中を読めば、リンクがあるため中止になる
        var moved = await _library.MoveFilesAsync(New);
        Assert.Equal(2, moved.Count);
        Assert.Equal(0, await AssetFolderMover.DeleteOldAsync(Old, moved));
        Assert.True(Directory.Exists(link));
    }

    [Fact]
    public async Task 日時が丸められる移動先でも作ったコピーは消せる()
    {
        await Register("A");
        var moved = await _library.MoveFilesAsync(New);
        foreach (var file in Directory.GetFiles(New, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(2, await AssetFolderMover.DeleteOldAsync(New, moved));
        Assert.Equal(0, await AssetFolderMover.DeleteOldAsync(New, moved, checkTime: false));
        Assert.False(Directory.Exists(New));
    }

    // ---- リンク

    /// <summary>管理フォルダの外に、読み取り専用のファイルを1つ持つフォルダを作る。</summary>
    private string Outside()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, "outside")).FullName;
        File.WriteAllText(Path.Combine(folder, "keep.txt"), "x");
        File.SetAttributes(Path.Combine(folder, "keep.txt"), FileAttributes.ReadOnly);
        return folder;
    }

    [Fact]
    public async Task 登録するフォルダの中のリンクは_取り込まずに知らせる()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, "src", "リンク")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        Directory.CreateSymbolicLink(Path.Combine(folder, "先"), Outside());
        File.CreateSymbolicLink(Path.Combine(folder, "b.txt"), Path.Combine(folder, "a.txt"));
        var (asset, warnings) = await _library.RegisterAsync(folder, StorageMode.Copy, new AssetInfo { Title = "a", Category = "衣装" });
        Assert.Contains("2件", Assert.Single(warnings));
        Assert.Contains("「先」", warnings[0]);
        Assert.Equal(["a.txt"], (await _library.Files.ListAsync(asset)).Select(f => f.RelativePath));
    }

    [Fact]
    public async Task 上を指すリンクがあっても_参照の一覧は重複しない()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, "src", "循環")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        Directory.CreateSymbolicLink(Path.Combine(folder, "上"), Path.GetDirectoryName(folder)!);
        var (asset, _) = await _library.RegisterAsync(folder, StorageMode.Reference, new AssetInfo { Title = "a", Category = "衣装" });
        Assert.Equal(["a.txt"], (await _library.Files.ListAsync(asset)).Select(f => f.RelativePath));
    }

    [Fact]
    public async Task 削除しても_リンクの先は変わらない()
    {
        var (asset, outside) = (await Register("A"), Outside());
        Directory.CreateSymbolicLink(Path.Combine(_library.Files.GetRoot(asset), "先"), outside);
        await _library.Delete(asset);
        Assert.Empty(Directory.GetFileSystemEntries(Old));
        Assert.True((File.GetAttributes(Path.Combine(outside, "keep.txt")) & FileAttributes.ReadOnly) != 0);
    }

    [Fact]
    public async Task 管理フォルダにリンクがあれば移さず_後から増えたリンクの先も消さない()
    {
        var (asset, outside) = (await Register("A"), Outside());
        var folder = Path.Combine(_library.Files.GetRoot(asset), "中");
        var link = Path.Combine(folder, "先");
        Directory.CreateSymbolicLink(link, outside);
        Assert.Contains(link, (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New))).Message);
        Assert.Empty(Leftovers);

        Directory.Delete(link);
        var moved = await _library.MoveFilesAsync(New);
        Directory.Move(folder, Path.Combine(Root, "移した中"));
        Directory.CreateSymbolicLink(folder, Path.Combine(Root, "移した中"));
        await AssetFolderMover.DeleteOldAsync(Old, moved);
        Assert.True(File.Exists(Path.Combine(Root, "移した中", "a.txt")));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    // ---- 見つからないファイルと、途中で終わった処理

    [Fact]
    public async Task 一部が見つからなければ_確認なしに移さない()
    {
        var a = await Register("A");
        await Register("B");
        Directory.Delete(_library.Files.GetRoot(a), true);
        Assert.Equal(1, _library.CountMissing());
        Assert.Contains("1件", (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New))).Message);
        Assert.Equal(Old, _library.Files.Folder);
        Assert.Equal(2, (await _library.MoveFilesAsync(New, allowMissing: true)).Count);
    }

    [Fact]
    public async Task 登録を消せなければ_ファイルを元に戻す()
    {
        var asset = await Register("A");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _library.Files.Delete(asset, () => throw new InvalidOperationException()));
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
        Assert.Single(Directory.GetDirectories(Old));
    }

    [Fact]
    public async Task 途中で終わった削除と移動の残りを_次の起動で消す()
    {
        await Register("A");
        var deleting = Directory.CreateDirectory(Path.Combine(Old, $".deleting-{Guid.NewGuid()}")).FullName;
        File.WriteAllText(Path.Combine(deleting, "a"), "a");
        var working = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(New)!, ".moving-assets")).FullName;
        File.WriteAllText(Path.Combine(working, "a"), "a");
        new StorageSettings { MovingTo = New }.Save(Path.Combine(Data, "storage.json"));

        Reopen();
        await _library.Cleanup;
        Assert.False(Directory.Exists(deleting));
        Assert.False(Directory.Exists(working));
        Assert.Null(StorageSettings.Load(Path.Combine(Data, "storage.json")).MovingTo);
        Assert.Equal(Old, _library.Files.Folder);
    }

    [Fact]
    public async Task 残りを消している間に保存場所が消えても_失敗にしない()
    {
        await _library.Cleanup;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var unplug = Task.Run(() => // 外付けドライブを外したときなど。失敗が残ると、起動し直すまで保存場所を変更できない
        {
            while (!stop.IsCancellationRequested)
            {
                try { Directory.CreateDirectory(Old); Directory.Delete(Old); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Windowsでは、調べている間は消せないことがある
            }
        });
        while (!stop.IsCancellationRequested) _library.Files.DeleteAbandoned();
        await unplug;
    }

    [Fact]
    public async Task 登録を消す前に終わった削除は_次の起動で取り消す()
    {
        var (a, b) = (await Register("A"), await Register("B"));
        foreach (var asset in new[] { a, b }) Directory.Move(_library.Files.GetRoot(asset), Path.Combine(Old, $".deleting-{asset.Id}"));
        Directory.CreateDirectory(_library.Files.GetRoot(b)); // 元の場所にも別のものがある
        Reopen();
        await _library.Cleanup;
        Assert.Equal(2, (await _library.Files.ListAsync(a)).Count);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Old, $"削除の途中-{b.Id}"), "*", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetDirectories(Old, ".deleting-*"));
    }

    [Fact]
    public async Task 控えだけを書けなくても_保存場所は切り替わる()
    {
        var asset = await Register("A");
        Directory.CreateDirectory(Path.Combine(Data, "storage.json.bak"));
        await _library.MoveFilesAsync(New);
        Reopen();
        Assert.Equal(New, _library.Files.Folder);
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 移し終えたデータは_設定を読めなくても元の名前に戻さない(bool locked)
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        new AssetLibrary(renamed).Dispose();
        var settings = Path.Combine(renamed, "storage.json");
        File.WriteAllText(settings, "{");
        using (locked ? File.Open(settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
            Assert.False(AssetLibrary.MoveOldData(old, renamed));
        Assert.True(File.Exists(Path.Combine(renamed, "library.db")));
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public async Task 移している間だけ移動先を記録する()
    {
        await Register("A");
        string? during = null;
        await _library.MoveFilesAsync(New, new Immediate(_ => during ??= StorageSettings.Load(Path.Combine(Data, "storage.json")).MovingTo));
        Assert.Equal(New, during);
        var settings = StorageSettings.Load(Path.Combine(Data, "storage.json"));
        Assert.Equal((New, null), (settings.AssetsFolder, settings.MovingTo));
    }

    [Fact]
    public async Task 登録と結び付かないフォルダを見つける()
    {
        await Register("A");
        var orphan = Directory.CreateDirectory(Path.Combine(Old, Guid.NewGuid().ToString())).FullName;
        Directory.CreateDirectory(Path.Combine(Old, "自分で作ったフォルダ"));
        Assert.Equal([orphan], _library.Files.FindUnregistered(_library.Store.GetAssets()));
    }

    [Fact]
    public async Task 管理フォルダの中は参照でも登録できない()
    {
        var asset = await Register("A");
        var reference = await Register("参照", StorageMode.Reference);
        var root = _library.Files.GetRoot(asset);
        await Assert.ThrowsAsync<LibraryException>(() => _library.RegisterAsync(root, StorageMode.Reference, new AssetInfo { Title = "B", Category = "衣装" }));
        Assert.Throws<LibraryException>(() => _library.SetReferencePath(reference.Id, root));
        Assert.Equal(2, _library.Store.GetAssets().Count);
    }

    [Fact]
    public void 設定が壊れたら控えからの戻し方を示す()
    {
        var path = Path.Combine(Data, "storage.json");
        _library.Dispose();
        File.WriteAllText(path, "");
        Assert.DoesNotContain(".bak", Assert.Throws<LibraryException>(() => StorageSettings.Load(path)).Message);

        new StorageSettings { AssetsFolder = New }.Save(path);
        File.WriteAllText(path, "");
        Assert.Contains(".bak", Assert.Throws<LibraryException>(() => StorageSettings.Load(path)).Message);
        File.Move(path + ".bak", path, overwrite: true);
        Assert.Equal(New, StorageSettings.Load(path).AssetsFolder);
    }

    [Fact]
    public void 引き継ぎで設定の保存だけに失敗していたら_次の起動で直す()
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        new AssetLibrary(renamed).Dispose();
        new StorageSettings { AssetsFolder = Path.Combine(old, "assets") }.Save(Path.Combine(renamed, "storage.json"));
        Assert.False(AssetLibrary.MoveOldData(old, renamed));
        Assert.Equal(Path.Combine(renamed, "assets"), StorageSettings.Load(Path.Combine(renamed, "storage.json")).AssetsFolder);
    }

    private sealed class Immediate(Action<MoveProgress> action) : IProgress<MoveProgress>
    {
        public void Report(MoveProgress value) => action(value);
    }

    [Fact]
    public void 容量の計算を途中で止められる()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, "size")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "12345");
        Assert.Equal(5, AssetFolderMover.GetSize(folder));
        Assert.Throws<OperationCanceledException>(() => AssetFolderMover.GetSize(folder, new CancellationToken(true)));
    }

    [Fact]
    public void アセットの容量には点で始まるものも含める()
    {
        var asset = Directory.CreateDirectory(Path.Combine(Root, "asset")).FullName;
        Directory.CreateDirectory(Path.Combine(asset, ".textures"));
        File.WriteAllText(Path.Combine(asset, "a.txt"), "123");
        File.WriteAllText(Path.Combine(asset, ".textures", "b.png"), "12345");
        Assert.Equal(8, AssetFolderMover.GetAssetSize(asset));
    }

    [Fact]
    public void 名前を変える前のデータを移す()
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        Assert.False(AssetLibrary.MoveOldData(old, renamed));
        Assert.False(Directory.Exists(renamed));

        using (var library = new AssetLibrary(old))
        {
            library.Store.AddCategory("自作");
            library.Cleanup.Wait(); // 裏で中を調べている間は、Windowsではフォルダを移せない
        }
        Directory.CreateDirectory(Path.Combine(old, "assets"));
        File.WriteAllText(Path.Combine(old, "assets", "a.txt"), "x");
        new StorageSettings { AssetsFolder = Path.Combine(old, "assets") }.Save(Path.Combine(old, "storage.json"));

        Assert.True(AssetLibrary.MoveOldData(old, renamed));
        Assert.False(Directory.Exists(old));
        using (var library = new AssetLibrary(renamed))
        {
            Assert.Contains("自作", library.Store.GetCategories());
            Assert.Equal(Path.Combine(renamed, "assets"), library.Files.Folder);
        }
        Assert.True(File.Exists(Path.Combine(renamed, "assets", "a.txt")));
    }

    [Fact]
    public async Task 前のデータが一時的に使用中でも_待ってから移す()
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        using (var library = new AssetLibrary(old)) library.Cleanup.Wait();
        var inUse = File.Open(Path.Combine(old, "library.db"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var release = Task.Delay(500).ContinueWith(_ => inUse.Dispose()); // Windowsでは、閉じるまでフォルダを移せない
        Assert.True(AssetLibrary.MoveOldData(old, renamed));
        await release;
        Assert.True(File.Exists(Path.Combine(renamed, "library.db")));
    }

    [Fact]
    public void 移せなければ前のデータがそのまま残る()
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        new AssetLibrary(old).Dispose();
        var settings = Path.Combine(old, "storage.json");
        File.WriteAllText(settings, "{}");
        using (File.Open(settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // ほかのアプリが使用中
            Assert.Throws<LibraryException>(() => AssetLibrary.MoveOldData(old, renamed));
        File.WriteAllText(renamed, "同じ名前のファイル");
        Assert.Throws<LibraryException>(() => AssetLibrary.MoveOldData(old, renamed));
        Assert.True(File.Exists(Path.Combine(old, "library.db")));
    }

    [Fact]
    public void 新しい場所があれば前のデータに触れない()
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        new AssetLibrary(old).Dispose();
        new AssetLibrary(renamed).Dispose();
        Assert.False(AssetLibrary.MoveOldData(old, renamed));
        Assert.True(File.Exists(Path.Combine(old, "library.db")));
    }

    [Fact]
    public void 外の保存場所の設定は変えない()
    {
        var (old, renamed) = (Path.Combine(Root, "AssetLoader"), Path.Combine(Root, "AvatarAssetLoader"));
        new AssetLibrary(old).Dispose();
        new StorageSettings { AssetsFolder = New }.Save(Path.Combine(old, "storage.json"));
        Assert.True(AssetLibrary.MoveOldData(old, renamed));
        Assert.Equal(New, StorageSettings.Load(Path.Combine(renamed, "storage.json")).AssetsFolder);
    }

    // ---- リセット

    private static readonly string[] Settings = ["projects.json", "bridge.json", "booth.json", "appearance.json", "window.json", "update.json", "library.v1.db"];

    private void WriteAppData()
    {
        foreach (var file in Settings) File.WriteAllText(Path.Combine(Data, file), "{}");
        foreach (var folder in new[] { "logs", "booth", "temp", "updates" })
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Data, folder)).FullName, "a.txt"), "a");
        File.WriteAllText(Path.Combine(Data, "利用者のメモ.txt"), "a");
    }

    private string[] Remaining => Directory.GetFileSystemEntries(Data).Select(f => Path.GetFileName(f)!).Order().ToArray();

    [Fact]
    public async Task リセットすると_アセットのファイルとアプリのもの以外だけが残る()
    {
        var asset = await Register("A");
        WriteAppData();
        await LibraryReset.StartAsync(Data, _library, deleteFiles: false);
        Assert.Single(_library.Store.GetAssets()); // 開き直すまでは消さない
        _library.Dispose();
        Assert.True(LibraryReset.Finish(Data));
        Assert.Equal(["assets", "利用者のメモ.txt"], Remaining);
        Assert.False(LibraryReset.Finish(Data));

        _library = new AssetLibrary(Data);
        Assert.Empty(_library.Store.GetAssets());
        Assert.True(File.Exists(Path.Combine(Old, asset.Id.ToString(), "中", "a.txt")));
    }

    [Fact]
    public async Task リセットで変えた保存場所のファイルも消せる_ほかのファイルと参照元は残る()
    {
        await Register("A");
        await Register("B", StorageMode.Reference);
        var moved = await _library.MoveFilesAsync(New);
        await AssetFolderMover.DeleteOldAsync(Old, moved);
        Directory.CreateDirectory(Path.Combine(New, Guid.NewGuid().ToString())); // 登録と結び付かないもの
        File.WriteAllText(Path.Combine(Root, "drive", "ほか.txt"), "a");
        await LibraryReset.StartAsync(Data, _library, deleteFiles: true);
        Assert.Equal([Path.Combine(Root, "drive", "ほか.txt")], Directory.GetFileSystemEntries(Path.Combine(Root, "drive")));
        _library.Dispose();
        Assert.True(LibraryReset.Finish(Data));
        await WaitForResetEnd();

        _library = new AssetLibrary(Data);
        Assert.Equal(Old, _library.Files.Folder);
        Assert.True(File.Exists(Path.Combine(Root, "src", "B", "中", "a.txt")));
    }

    [Fact]
    public async Task リセットを始められなければ_ファイルも設定も元のまま()
    {
        var asset = await Register("A");
        Directory.CreateDirectory(Path.Combine(Data, "reset.json.tmp")); // 印を書けない
        await Assert.ThrowsAsync<LibraryException>(() => LibraryReset.StartAsync(Data, _library, deleteFiles: true));
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
        Reopen();
        Assert.False(LibraryReset.Finish(Data));
        Assert.Single(_library.Store.GetAssets());
    }

    [Fact]
    public async Task 使用中のアセットがあれば_リセットで何も消さない()
    {
        if (!OperatingSystem.IsWindows()) return; // Linuxでは、使用中でもフォルダの名前を変えられる
        var (a, b) = (await Register("A"), await Register("B"));
        using (File.OpenRead(Path.Combine(_library.Files.GetRoot(b), "空.txt")))
            Assert.Contains("使用中", (await Assert.ThrowsAsync<LibraryException>(() => LibraryReset.StartAsync(Data, _library, deleteFiles: true))).Message);
        Assert.Equal(2, (await _library.Files.ListAsync(a)).Count);
        Assert.Equal(2, (await _library.Files.ListAsync(b)).Count);
        Assert.False(File.Exists(Path.Combine(Data, "reset.json")));
    }

    [Fact]
    public async Task ファイルを消している途中で終了しても_次の起動でリセットを終える()
    {
        var asset = await Register("A");
        await _library.MoveFilesAsync(New);
        Directory.Move(_library.Files.GetRoot(asset), Path.Combine(New, ".deleting-" + asset.Id));
        _library.Dispose();
        WriteResetMark(New);
        Assert.True(LibraryReset.Finish(Data));
        await WaitForResetEnd();
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Root, "drive")));
        _library = new AssetLibrary(Data);
        Assert.Empty(_library.Store.GetAssets());
    }

    [Fact]
    public async Task リセットの残りのファイルを消す前にまた終了しても_新しい登録を残して続ける()
    {
        _library.Dispose();
        var remains = Directory.CreateDirectory(Path.Combine(New, ".deleting-" + Guid.NewGuid())).FullName;
        File.WriteAllText(Path.Combine(remains, "a.txt"), "a");
        WriteResetMark(New, dataDeleted: true);
        _library = new AssetLibrary(Data);
        await Register("リセットの後に登録");
        _library.Dispose();

        Assert.False(LibraryReset.Finish(Data));
        await WaitForResetEnd();
        Assert.False(Directory.Exists(remains));
        _library = new AssetLibrary(Data);
        Assert.Single(_library.Store.GetAssets());
    }

    [Fact]
    public async Task リセットの印が壊れていれば_何も消さない()
    {
        await Register("A");
        _library.Dispose();
        File.WriteAllText(Path.Combine(Data, "reset.json"), "");
        Assert.False(LibraryReset.Finish(Data));
        Assert.False(File.Exists(Path.Combine(Data, "reset.json")));
        _library = new AssetLibrary(Data);
        Assert.Single(_library.Store.GetAssets());
    }

    private void WriteResetMark(string deletingFrom, bool dataDeleted = false) =>
        File.WriteAllText(Path.Combine(Data, "reset.json"), System.Text.Json.JsonSerializer.Serialize(new { DeletingFrom = deletingFrom, DataDeleted = dataDeleted }));

    // 残りのファイルは裏で消し、終わると印も消える
    private async Task WaitForResetEnd()
    {
        for (var i = 0; i < 200 && File.Exists(Path.Combine(Data, "reset.json")); i++) await Task.Delay(50);
        Assert.False(File.Exists(Path.Combine(Data, "reset.json")));
    }
}
