namespace AvatarAssetLoader.Core.Library;

/// <summary>アセットの登録・編集・削除。データベースと実体の食い違いが残らない順序で行う。</summary>
public sealed class AssetLibrary : IDisposable
{
    private readonly string _settingsPath;

    public AssetLibrary(string dataFolder)
    {
        _settingsPath = Path.Combine(dataFolder, "storage.json");
        var settings = StorageSettings.Load(_settingsPath);
        var assetsFolder = settings.AssetsFolder ?? Path.Combine(dataFolder, "assets");
        Store = new LibraryStore(Path.Combine(dataFolder, "library.db"));
        Files = new AssetFileStore(assetsFolder);
        Files.RestoreDeleting(Store.GetAssets());
        var files = Files;
        Cleanup = Task.Run(() =>
        {
            files.DeleteAbandoned();
            if (settings.MovingTo is not null) CleanUpMove(settings);
        });
    }

    /// <summary>前回の残りを消す処理。大きいことがあるため、起動を待たせない。</summary>
    public Task Cleanup { get; }

    // 保存場所を移している途中で終了した場合に、移動先に残ったコピーを消す
    private void CleanUpMove(StorageSettings settings)
    {
        try
        {
            if (!Directory.Exists(Path.GetPathRoot(settings.MovingTo))) return; // 移動先のドライブがつながったときに消す
            FolderTree.Delete(AssetFolderMover.WorkingFolder(settings.MovingTo!));
            settings.MovingTo = null;
            settings.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 次の起動でやり直す
        }
    }

    /// <summary>名前を変える前の版（AssetLoader）のデータを、新しい名前の場所へ移す。</summary>
    /// <returns>移したらtrue。移すものがないか、新しい場所が既にあれば何もせずfalse。</returns>
    public static bool MoveOldData(string oldFolder, string newFolder)
    {
        if (Directory.Exists(newFolder))
        {
            try
            {
                FixAssetsFolder(oldFolder, newFolder); // 前回、移した後の設定の保存だけに失敗していることがある
            }
            catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
            {
                // 移し終えたデータには触れない。設定を読めないことは、この後でデータを開くときに知らせる
            }
            return false;
        }
        try
        {
            if (!File.Exists(Path.Combine(oldFolder, "library.db"))) return false;
            StorageSettings.Load(Path.Combine(oldFolder, "storage.json")); // 読めなければ、移す前に知らせる
            FolderTree.Move(oldFolder, newFolder);
            FixAssetsFolder(oldFolder, newFolder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (!Directory.Exists(oldFolder)) Directory.Move(newFolder, oldFolder);
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                throw new LibraryException($"旧バージョンからのデータ移行が中断されました。データは次の場所に残っています。データフォルダを使用中のアプリを閉じてから、AvatarAssetLoaderを再起動してください。\n{newFolder}\n（{ex.Message}）", back);
            }
            throw new LibraryException($"以前のバージョンのデータを引き継げませんでした。データは元の場所に残っています。以前のバージョン（AssetLoader）や、データフォルダを使用中のアプリを閉じてから、AvatarAssetLoaderを再起動してください。\n移動先: {newFolder}\n（{ex.Message}）", ex);
        }
    }

    // 保存場所を変えた後に戻していると、データの場所の中を指していることがある
    private static void FixAssetsFolder(string oldFolder, string newFolder)
    {
        var path = Path.Combine(newFolder, "storage.json");
        var storage = StorageSettings.Load(path);
        if (storage.AssetsFolder is not { } assets || !AssetFolderMover.IsSameOrInside(assets, oldFolder) || Directory.Exists(assets)) return;
        storage.AssetsFolder = Path.Combine(newFolder, Path.GetRelativePath(oldFolder, assets));
        storage.Save(path);
    }

    public LibraryStore Store { get; }
    public AssetFileStore Files { get; private set; }

    /// <summary>コピー方式なのに、実体が見つからないアセットの数。</summary>
    public int CountMissing() => Store.GetAssets().Count(a => a.Storage == StorageMode.Copy && !Files.Exists(a));

    /// <summary>参照先を選び直す。</summary>
    public void SetReferencePath(Guid id, string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        Files.ThrowIfManaged(path);
        Store.SetReferencePath(id, path);
    }

    /// <summary>実体をすべて新しい場所へコピーし、照合できたら使う場所を切り替える。元のファイルは残る。</summary>
    /// <param name="allowMissing">実体が見つからないアセットがあっても続けるか。</param>
    public async Task<IReadOnlyList<MovedFile>> MoveFilesAsync(string newFolder, IProgress<MoveProgress>? progress = null, CancellationToken ct = default, bool allowMissing = false)
    {
        // 外付けドライブなどがつながっていないと、空の状態として切り替わり、登録済みのファイルを見失う
        if (Store.GetAssets().Any(a => a.Storage == StorageMode.Copy)) Files.ThrowIfNoDrive();

        // フォルダが消えた場合や、別のドライブが同じ文字で割り当てられた場合など、ドライブはあっても中身が足りないことがある
        if (!allowMissing && CountMissing() is > 0 and var missing)
            throw new LibraryException($"ファイルが見つからないアセットが{missing}件あります。外付けドライブなどが接続されているか確認してください。");

        await Cleanup;
        var current = StorageSettings.Load(_settingsPath).AssetsFolder;
        IReadOnlyList<MovedFile> moved;
        try
        {
            new StorageSettings { AssetsFolder = current, MovingTo = newFolder }.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"保存場所を変更できませんでした。元の保存場所を引き続き使用します。（{ex.Message}）", ex);
        }
        try
        {
            moved = await AssetFolderMover.CopyAsync(Files.Folder, newFolder, progress, ct);
        }
        catch
        {
            try
            {
                new StorageSettings { AssetsFolder = current }.Save(_settingsPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 次の起動で、残ったコピーを探して消すだけなので支障はない
            }
            throw;
        }
        try
        {
            new StorageSettings { AssetsFolder = newFolder }.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                await AssetFolderMover.DeleteOldAsync(newFolder, moved, checkTime: false); // いま作ったコピーだけを消す
            }
            catch (LibraryException)
            {
                // コピーが残っても元の場所は使えるため、保存できなかった理由を優先して伝える
            }
            throw new LibraryException($"保存場所を変更できませんでした。元の保存場所を引き続き使用します。（{ex.Message}）", ex);
        }
        Files = new AssetFileStore(newFolder);
        return moved;
    }

    /// <returns>登録したアセットと、一部を取り込めなかった場合の説明。</returns>
    public async Task<(Asset Asset, IReadOnlyList<string> Warnings)> RegisterAsync(
        string sourcePath, StorageMode mode, AssetInfo info, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        if (!Path.Exists(source)) throw new LibraryException($"「{source}」が見つかりません。");
        if (mode == StorageMode.Reference && File.Exists(source) && ArchiveExtractor.IsArchive(source))
            throw new LibraryException("圧縮ファイルは参照先に指定できません。管理フォルダにコピーして登録してください。");
        if (mode == StorageMode.Reference) Files.ThrowIfManaged(source);

        var asset = new Asset(Guid.NewGuid(), info, mode, mode == StorageMode.Reference ? source : null, DateTime.UtcNow);
        var warnings = mode == StorageMode.Copy ? await Files.ImportAsync(asset.Id, source, progress, ct) : [];
        try
        {
            Store.Add(asset);
        }
        catch
        {
            await Files.Delete(asset); // いま取り込んだ複製だけを消す
            throw;
        }
        return (asset, warnings);
    }

    /// <summary>登録済みのアセットにファイルを追加する。名前などは変更せず、対応アバターとタグは重複を除いて追加する。</summary>
    /// <param name="askOverwrite">同名で内容の異なるunitypackageがある場合に、上書きするかどうかを確認する関数。</param>
    public Task<MergeResult> MergeAsync(Asset target, string sourcePath, IEnumerable<string> avatars, IEnumerable<string> tags,
        Func<IReadOnlyList<string>, CancellationToken, Task<bool>> askOverwrite, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var info = target.Info with
        {
            Avatars = target.Info.Category == LibraryStore.AvatarCategory ? target.Info.Avatars : target.Info.Avatars.Union(avatars, StringComparer.OrdinalIgnoreCase).ToList(),
            Tags = target.Info.Tags.Union(tags).ToList(),
        };
        return Files.AddAsync(target, Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath)), askOverwrite, () => Store.Update(target.Id, info), progress, ct);
    }

    /// <summary>実体と登録を消す。使用中で消せなければ、どちらも残る。</summary>
    /// <returns>中のファイルを消し終わるまでの処理。登録はすぐに消える。</returns>
    public Task Delete(Asset asset) => Files.Delete(asset, () => Store.Delete(asset.Id));

    public void Dispose() => Store.Dispose();
}
