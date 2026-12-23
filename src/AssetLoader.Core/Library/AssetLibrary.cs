namespace AssetLoader.Core.Library;

/// <summary>アセットの登録・編集・削除。データベースと実体の食い違いが残らない順序で行う。</summary>
public sealed class AssetLibrary : IDisposable
{
    private readonly string _settingsPath;

    public AssetLibrary(string dataFolder)
    {
        _settingsPath = Path.Combine(dataFolder, "storage.json");
        var assetsFolder = StorageSettings.Load(_settingsPath).AssetsFolder ?? Path.Combine(dataFolder, "assets");
        Store = new LibraryStore(Path.Combine(dataFolder, "library.db"));
        Files = new AssetFileStore(assetsFolder);
        Files.DeleteAbandoned();
    }

    public LibraryStore Store { get; }
    public AssetFileStore Files { get; private set; }

    /// <summary>実体をすべて新しい場所へコピーし、照合できたら使う場所を切り替える。元のファイルは残る。</summary>
    public async Task<IReadOnlyList<MovedFile>> MoveFilesAsync(string newFolder, IProgress<MoveProgress>? progress = null, CancellationToken ct = default)
    {
        var moved = await AssetFolderMover.CopyAsync(Files.Folder, newFolder, progress, ct);
        new StorageSettings { AssetsFolder = newFolder }.Save(_settingsPath);
        Files = new AssetFileStore(newFolder);
        return moved;
    }

    /// <returns>登録したアセットと、一部を展開できなかった場合の説明。</returns>
    public async Task<(Asset Asset, IReadOnlyList<string> Warnings)> RegisterAsync(
        string sourcePath, StorageMode mode, AssetInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        if (!Path.Exists(source)) throw new LibraryException($"「{source}」が見つかりません。");
        if (mode == StorageMode.Reference && File.Exists(source) && ArchiveExtractor.IsArchive(source))
            throw new LibraryException("圧縮ファイルは参照では登録できません。コピーを選んでください。");

        var asset = new Asset(Guid.NewGuid(), info, mode, mode == StorageMode.Reference ? source : null, DateTime.UtcNow);
        var warnings = mode == StorageMode.Copy ? await Files.ImportAsync(asset.Id, source, progress, ct) : [];
        try
        {
            Store.Add(asset);
        }
        catch
        {
            Files.Delete(asset); // いま取り込んだ複製だけを消す
            throw;
        }
        return (asset, warnings);
    }

    /// <summary>実体を先に消し、成功したら登録を消す。使用中で消せなければ登録も残る。</summary>
    public void Delete(Asset asset)
    {
        Files.Delete(asset);
        Store.Delete(asset.Id);
    }

    public void Dispose() => Store.Dispose();
}
