using AvatarAssetLoader.Core.Library;

namespace AvatarAssetLoader.Core.Tests;

public class StorageTests : TempFolder
{
    private AssetLibrary _library;
    private string Data => Path.Combine(Root, "data");
    private string Old => Path.Combine(Data, "assets");
    private string New => AssetFolderMover.TargetIn(Path.Combine(Root, "drive"));

    public StorageTests() => _library = new AssetLibrary(Path.Combine(Root, "data"));

    protected override void BeforeDelete() => _library.Dispose();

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
    public async Task 元の場所が見つからないときは_登録があれば切り替えない()
    {
        var asset = await Register("A");
        Directory.Move(Old, Old + "-外した");
        Assert.Contains("見つかりません", (await Assert.ThrowsAsync<LibraryException>(() => _library.MoveFilesAsync(New))).Message);
        Assert.Empty(Leftovers);

        Directory.Move(Old + "-外した", Old);
        Reopen();
        Assert.Equal(2, (await _library.Files.ListAsync(asset)).Count);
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

        using (var library = new AssetLibrary(old)) library.Store.AddCategory("自作");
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
}
