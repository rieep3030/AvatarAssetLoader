namespace AvatarAssetLoader.Core.Library;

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

    /// <summary>名前を変える前の版（AssetLoader）のデータを、新しい名前の場所へ移す。</summary>
    /// <returns>移したらtrue。移すものがないか、新しい場所が既にあれば何もせずfalse。</returns>
    public static bool MoveOldData(string oldFolder, string newFolder)
    {
        if (Directory.Exists(newFolder) || !File.Exists(Path.Combine(oldFolder, "library.db"))) return false;
        try
        {
            var storage = StorageSettings.Load(Path.Combine(oldFolder, "storage.json"));
            Directory.Move(oldFolder, newFolder);
            // 保存場所を変えた後に戻していると、データの場所の中を指していることがある
            if (storage.AssetsFolder is { } assets && AssetFolderMover.IsSameOrInside(assets, oldFolder))
            {
                storage.AssetsFolder = Path.Combine(newFolder, Path.GetRelativePath(oldFolder, assets));
                storage.Save(Path.Combine(newFolder, "storage.json"));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!Directory.Exists(oldFolder)) Directory.Move(newFolder, oldFolder);
            throw new LibraryException($"以前のバージョンのデータを引き継げませんでした。データは元の場所に残っています。以前のバージョン（AssetLoader）や、データの場所を開いているアプリを閉じて、もう一度起動してください。\n移動先: {newFolder}\n（{ex.Message}）", ex);
        }
    }

    public LibraryStore Store { get; }
    public AssetFileStore Files { get; private set; }

    /// <summary>実体をすべて新しい場所へコピーし、照合できたら使う場所を切り替える。元のファイルは残る。</summary>
    public async Task<IReadOnlyList<MovedFile>> MoveFilesAsync(string newFolder, IProgress<MoveProgress>? progress = null, CancellationToken ct = default)
    {
        // 外付けドライブなどがつながっていないと、空の状態として切り替わり、登録済みのファイルを見失う
        if (!Directory.Exists(Files.Folder) && Store.GetAssets().Any(a => a.Storage == StorageMode.Copy))
            throw new LibraryException($"現在の保存場所が見つかりません。ドライブが接続されているか確認してください。\n{Files.Folder}");

        var moved = await AssetFolderMover.CopyAsync(Files.Folder, newFolder, progress, ct);
        try
        {
            new StorageSettings { AssetsFolder = newFolder }.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                await AssetFolderMover.DeleteOldAsync(newFolder, moved); // いま作ったコピーだけを消す
            }
            catch (LibraryException)
            {
                // コピーが残っても元の場所は使えるため、保存できなかった理由を優先して伝える
            }
            throw new LibraryException($"保存場所の設定を保存できませんでした。元の場所を使い続けます。（{ex.Message}）", ex);
        }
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
