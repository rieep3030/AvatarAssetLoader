using System.IO.Enumeration;

namespace AvatarAssetLoader.Core.Library;

/// <summary>アセットの実体（ファイル）の出し入れ。元のファイルは変更しない。</summary>
public sealed class AssetFileStore(string assetsFolder)
{
    private const string StagingPrefix = ".staging-";
    private const string DeletingPrefix = ".deleting-";
    private const string ConflictPrefix = "削除の途中-";
    private readonly HashSet<string> _keep = [];
    private const int MaxNesting = 3; // 圧縮ファイルの中の圧縮ファイルを、何段まで展開するか

    public string Folder => assetsFolder;

    /// <summary>保存場所のドライブや共有フォルダがつながっているか。フォルダだけが消えていても、つながっていればtrue。</summary>
    public bool IsDriveReady => Directory.Exists(Path.GetPathRoot(Path.GetFullPath(assetsFolder)));

    internal void ThrowIfNoDrive()
    {
        if (!IsDriveReady) throw new LibraryException($"保存場所のドライブが見つかりません。接続してからやり直してください。\n{assetsFolder}");
    }

    public string GetRoot(Asset asset) => asset.Storage == StorageMode.Copy ? CopyFolder(asset.Id) : asset.ReferencePath!;

    private string CopyFolder(Guid id) => Path.Combine(assetsFolder, id.ToString());

    /// <summary>
    /// 管理フォルダへ取り込む。圧縮ファイルは、フォルダの中にあるものも含めて展開する。
    /// すべて終わるまで正式な場所には置かず、失敗したら跡を残さない。
    /// </summary>
    /// <returns>展開できなかった圧縮ファイルと、取り込まなかったリンクの説明。</returns>
    public Task<IReadOnlyList<string>> ImportAsync(Guid id, string sourcePath, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Import(id, sourcePath, progress, ct), ct);

    private IReadOnlyList<string> Import(Guid id, string source, IProgress<string>? progress, CancellationToken ct)
    {
        var staging = Path.Combine(assetsFolder, StagingPrefix + id);
        try
        {
            var warnings = Stage(source, staging, progress, ct);
            FolderTree.Move(staging, CopyFolder(id));
            return warnings;
        }
        catch (Exception ex)
        {
            TryDelete(staging);
            if (ex is IOException or UnauthorizedAccessException)
                throw new LibraryException($"ファイルを取り込めませんでした。（{ex.Message}）", ex);
            throw;
        }
    }

    // ファイルを作業用フォルダにコピーまたは展開する
    private List<string> Stage(string source, string staging, IProgress<string>? progress, CancellationToken ct)
    {
        var warnings = new List<string>();
        Directory.CreateDirectory(staging);
        void Report(string file) => progress?.Report(Path.GetFileName(file));

        if (Directory.Exists(source)) CopyFolderContents(source, staging, warnings, Report, ct);
        else if (ArchiveExtractor.IsArchive(source)) ArchiveExtractor.Extract(source, staging, Report, ct);
        else if (File.Exists(source)) CopyFile(source, Path.Combine(staging, Path.GetFileName(source)), ct);
        else throw new LibraryException($"「{source}」が見つかりません。");

        ExtractNested(staging, 1, warnings, Report, ct);
        if (!HasFiles(staging)) throw new LibraryException("登録できるファイルがありません。");
        return warnings;
    }

    private static bool HasFiles(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any();

    /// <summary>
    /// 登録済みのアセットの管理フォルダ内に、取り込み元の名前でフォルダを作成し、ファイルを追加する。
    /// 同名のunitypackageは、内容が同じなら除外し、異なる場合は上書きするかどうかを確認する。失敗時は変更を取り消す。
    /// </summary>
    /// <param name="askOverwrite">上書きで削除されるファイルの相対パスの一覧を受け取り、上書きが承認された場合にtrueを返す関数。</param>
    /// <param name="commit">登録情報を更新する処理。</param>
    public async Task<MergeResult> AddAsync(Asset asset, string source, Func<IReadOnlyList<string>, CancellationToken, Task<bool>> askOverwrite, Action commit, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ThrowIfNoDrive();
        var root = CopyFolder(asset.Id);
        if (asset.Storage != StorageMode.Copy || !Directory.Exists(root)) throw new LibraryException("統合先のフォルダが見つかりません。");
        var staging = Path.Combine(assetsFolder, StagingPrefix + Guid.NewGuid());
        var removed = Path.Combine(assetsFolder, DeletingPrefix + Guid.NewGuid()); // 処理が中断された場合は次回起動時に削除する
        try
        {
            var (warnings, same, conflicts) = await Task.Run(() =>
            {
                var notes = Stage(source, staging, progress, ct);
                var (count, found) = Compare(staging, root, ct);
                return (notes, count, found);
            }, ct);
            var old = conflicts.SelectMany(c => c.Old).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            var overwrite = old.Count > 0 && await askOverwrite(old.Select(f => Path.GetRelativePath(root, f)).ToList(), ct);
            ct.ThrowIfCancellationRequested();
            if (!overwrite)
            {
                foreach (var (file, _) in conflicts) DeleteFile(file);
                old.Clear();
            }
            if (!HasFiles(staging)) throw new LibraryException(same > 0 ? "同じ内容のファイルがすでにあるため、追加するファイルがありません。" : "追加するファイルがありません。");
            var added = FolderTree.Files(staging).Count();

            var undo = await Task.Run(() => Place(staging, ArchiveExtractor.Unique(Path.Combine(root, AddedName(source))), old, removed));
            try
            {
                ct.ThrowIfCancellationRequested(); // 移動中にキャンセルされた場合は元に戻す
                commit();
            }
            catch
            {
                await Task.Run(undo);
                throw;
            }
            await Task.Run(() => TryDelete(removed));
            return new MergeResult(added, old.Count, overwrite ? 0 : conflicts.Count, same, warnings);
        }
        catch (Exception ex)
        {
            await Task.Run(() => TryDelete(staging));
            if (ex is IOException or UnauthorizedAccessException)
                throw new LibraryException($"ファイルを追加できませんでした。Unityなどでファイルを使用していないか確認してください。（{ex.Message}）", ex);
            throw;
        }
    }

    private static string AddedName(string source) =>
        ArchiveExtractor.SafeName(Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source));

    /// <summary>取り込んだunitypackageを登録済みの同名ファイルと比較し、内容も同じ場合は取り込み分を削除する。</summary>
    /// <returns>内容が一致した件数と、内容が異なるファイルの組み合わせの一覧。</returns>
    private static (int Same, List<(string File, List<string> Old)> Conflicts) Compare(string staging, string root, CancellationToken ct)
    {
        var existing = Packages(root).ToLookup(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        var kept = new HashSet<string>(); // 取り込んだファイルと内容が一致した既存ファイルは上書きの対象から外す
        var different = new List<string>();
        var same = 0;
        foreach (var file in Packages(staging))
        {
            if (existing[Path.GetFileName(file)].FirstOrDefault(old => HasSameContent(old, file, ct)) is { } match)
            {
                kept.Add(match);
                DeleteFile(file);
                same++;
            }
            else different.Add(file);
        }
        return (same, different.Select(f => (File: f, Old: existing[Path.GetFileName(f)].Where(o => !kept.Contains(o)).ToList())).Where(c => c.Old.Count > 0).ToList());

        static List<string> Packages(string folder) => FolderTree.Files(folder).Where(f => !FolderTree.IsLink(f) && AssetFile.HasPackageName(f.Name)).Select(f => f.FullName).ToList();
    }

    private static bool HasSameContent(string a, string b, CancellationToken ct)
    {
        using var first = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var second = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        if (first.Length != second.Length) return false;
        var (left, right) = (new byte[1 << 20], new byte[1 << 20]);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var count = first.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            if (second.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != count || !left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
            if (count < left.Length) return true;
        }
    }

    // 読み取り専用のままだと、Windowsで削除に失敗する
    private static void DeleteFile(string file)
    {
        File.SetAttributes(file, FileAttributes.Normal);
        File.Delete(file);
    }

    /// <summary>取り込んだフォルダを統合先に移動し、上書き対象の既存ファイルを一時的に退避する。</summary>
    /// <returns>移動したフォルダとファイルを元の場所に戻す処理。</returns>
    private static Action Place(string staging, string target, IReadOnlyList<string> old, string removed)
    {
        var moved = new List<(string From, string To)>();
        FolderTree.Move(staging, target);
        try
        {
            if (old.Count > 0) Directory.CreateDirectory(removed);
            foreach (var file in old)
            {
                var to = Path.Combine(removed, moved.Count.ToString());
                File.Move(file, to);
                moved.Add((file, to));
            }
        }
        catch
        {
            Undo();
            throw;
        }
        return Undo;

        void Undo()
        {
            foreach (var (from, to) in moved) File.Move(to, from);
            FolderTree.Move(target, staging);
            TryDelete(removed);
        }
    }

    private void CopyFolderContents(string source, string target, List<string> warnings, Action<string> onFile, CancellationToken ct)
    {
        var from = Path.GetFullPath(source);
        ThrowIfManaged(from);

        // リンクをたどると、無関係な場所まで取り込んだり、終わらなくなったりする
        var files = FolderTree.Files(from).Where(f => !FolderTree.IsLink(f)).ToList();
        if (FolderTree.Links(from) is { Count: > 0 } links)
            warnings.Add($"次のリンク（{links.Count}件）の参照先は取り込みませんでした: {string.Join("、", links.Take(5).Select(l => $"「{Path.GetRelativePath(from, l)}」"))}{(links.Count > 5 ? "など" : "")}");
        ArchiveExtractor.CheckFreeSpace(target, files.Sum(f => f.Length), Path.GetFileName(from));
        foreach (var file in files)
        {
            onFile(file.Name);
            CopyFile(file.FullName, Path.Combine(target, Path.GetRelativePath(from, file.FullName)), ct);
        }
    }

    /// <summary>管理フォルダと重なる場所なら例外にする。参照で登録すると、元のアセットの削除や保存場所の変更で見つからなくなる。</summary>
    public void ThrowIfManaged(string path)
    {
        if (AssetFolderMover.IsSameOrInside(assetsFolder, path) || AssetFolderMover.IsSameOrInside(path, assetsFolder))
            throw new LibraryException("AvatarAssetLoaderの管理フォルダは登録できません。別のフォルダを選んでください。");
    }

    private static void CopyFile(string source, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            ArchiveExtractor.CopyStream(input, output, ct);
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
    }

    // 取り込んだ中にある圧縮ファイルを、同じ場所に同じ名前のフォルダとして展開する
    private static void ExtractNested(string folder, int depth, List<string> warnings, Action<string> onFile, CancellationToken ct)
    {
        foreach (var archive in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(ArchiveExtractor.IsArchive).ToList())
        {
            if (depth > MaxNesting)
            {
                warnings.Add($"「{Path.GetFileName(archive)}」は、圧縮ファイルの入れ子が{MaxNesting}階層を超えるため、展開しませんでした。");
                continue;
            }
            var target = ArchiveExtractor.Unique(Path.Combine(Path.GetDirectoryName(archive)!, Path.GetFileNameWithoutExtension(archive)));
            try
            {
                ArchiveExtractor.Extract(archive, target, onFile, ct);
                File.Delete(archive); // 取り込み先に作った複製のほう。元のファイルではない
                ExtractNested(target, depth + 1, warnings, onFile, ct);
            }
            catch (LibraryException ex) when (!ex.AbortsImport)
            {
                FolderTree.Delete(target);
                warnings.Add($"{ex.Message}圧縮したまま保存しました。");
            }
        }
    }

    public Task<IReadOnlyList<AssetFile>> ListAsync(Asset asset) => Task.Run(() => List(GetRoot(asset)));

    private static IReadOnlyList<AssetFile> List(string root)
    {
        if (File.Exists(root)) return [new AssetFile(root, Path.GetFileName(root), new FileInfo(root).Length)];
        return FolderTree.Files(root, ignoreInaccessible: true)
            .Select(f => new AssetFile(f.FullName, Path.GetRelativePath(root, f.FullName), f.Length))
            .OrderByDescending(f => f.IsPackage).ThenBy(f => f.RelativePath, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public bool Exists(Asset asset) => Path.Exists(GetRoot(asset));

    /// <summary>管理フォルダ内の実体を消す。参照方式では何もしない。</summary>
    /// <param name="unregister">登録を消す処理。失敗したら実体を元に戻す。</param>
    /// <returns>中のファイルを消し終わるまでの処理。待たなくてもよい。</returns>
    public Task Delete(Asset asset, Action? unregister = null)
    {
        if (asset.Storage != StorageMode.Copy)
        {
            unregister?.Invoke();
            return Task.CompletedTask;
        }
        // 外付けドライブを外したまま登録だけを消すと、ファイルが取り残される
        ThrowIfNoDrive();
        var folder = CopyFolder(asset.Id);
        var deleting = Path.Combine(assetsFolder, DeletingPrefix + asset.Id);
        var exists = Directory.Exists(folder);
        try
        {
            // 先に名前を変える。中のファイルが使用中ならここで失敗するため、一部だけが消えた状態にならない
            if (exists) Directory.Move(folder, deleting);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"ファイルを削除できませんでした。Unityなどで使用中でないか確認してください。（{ex.Message}）", ex);
        }
        try
        {
            unregister?.Invoke();
        }
        catch
        {
            if (exists) Directory.Move(deleting, folder);
            throw;
        }
        return Task.Run(() => TryDelete(deleting)); // ファイルが多いと時間がかかる
    }

    // 消せなくても、次の起動でDeleteAbandonedが消す
    internal static void TryDelete(string folder)
    {
        try
        {
            FolderTree.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>管理フォルダの実体を、登録と結び付かないものも含めてすべて消す。アプリが作ったものでなければ残す。</summary>
    /// <param name="commit">消すと決まったときの処理。失敗したら実体を元に戻す。</param>
    public Task DeleteAllAsync(Action commit) => Task.Run(() =>
    {
        ThrowIfNoDrive();
        var renamed = new List<(string From, string To)>();
        try
        {
            // 1件の削除と同じく、先に名前を変える。使用中のものがあれば、何も消さずに終わる
            foreach (var folder in Directory.Exists(assetsFolder) ? Directory.GetDirectories(assetsFolder).Where(IsAsset) : [])
            {
                var deleting = Path.Combine(assetsFolder, DeletingPrefix + Path.GetFileName(folder));
                Directory.Move(folder, deleting);
                renamed.Add((folder, deleting));
            }
            commit();
        }
        catch (Exception ex)
        {
            foreach (var (from, to) in renamed)
            {
                try { Directory.Move(to, from); }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { } // 次の起動でRestoreDeletingが戻す
            }
            if (ex is IOException or UnauthorizedAccessException) throw new LibraryException($"アセットのファイルを削除できませんでした。Unityなどで使用中でないか確認してください。（{ex.Message}）", ex);
            throw;
        }
        DeleteRemains();

        static bool IsAsset(string folder) => Guid.TryParseExact(Path.GetFileName(folder), "D", out _);
    });

    /// <summary>削除中や取り込み途中のフォルダをすべて消す。使っている保存場所には、DeleteAbandonedを使う。</summary>
    /// <returns>消し終えたらtrue。使用中のものが残ったか、ドライブがつながっていなければfalse。</returns>
    internal bool DeleteRemains()
    {
        if (!IsDriveReady) return false;
        if (!Directory.Exists(assetsFolder)) return true;
        foreach (var folder in Remains()) TryDelete(folder);
        if (Remains().Any()) return false;
        DeleteIfEmpty(assetsFolder);
        if (Path.GetDirectoryName(assetsFolder) is { } parent && Path.GetFileName(parent) == "AvatarAssetLoader") DeleteIfEmpty(parent); // 保存場所を変えたときに作ったもの
        return true;

        IEnumerable<string> Remains() => new[] { DeletingPrefix, StagingPrefix, ConflictPrefix }.SelectMany(prefix => Directory.GetDirectories(assetsFolder, prefix + "*"));
        static void DeleteIfEmpty(string folder)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 空のフォルダが残るだけで、支障はない
            }
        }
    }

    /// <summary>どの登録とも結び付かないフォルダ。登録の途中で強制終了すると残ることがある。</summary>
    public IReadOnlyList<string> FindUnregistered(IEnumerable<Asset> assets)
    {
        if (!Directory.Exists(assetsFolder)) return [];
        var known = assets.Select(a => a.Id).ToHashSet();
        return Directory.EnumerateDirectories(assetsFolder).Where(f => Guid.TryParseExact(Path.GetFileName(f), "D", out var id) && !known.Contains(id)).ToList();
    }

    /// <summary>登録を消す前に終了した削除を取り消す。DeleteAbandonedより先に呼ぶ。</summary>
    public void RestoreDeleting(IEnumerable<Asset> assets)
    {
        foreach (var id in assets.Where(a => a.Storage == StorageMode.Copy).Select(a => a.Id))
        {
            var deleting = Path.Combine(assetsFolder, DeletingPrefix + id);
            if (!Directory.Exists(deleting)) continue;
            try
            {
                // 元の場所にもファイルがあれば、どちらが正しいか決められないため、両方残す
                Directory.Move(deleting, Directory.Exists(CopyFolder(id)) ? Path.Combine(assetsFolder, ConflictPrefix + id) : CopyFolder(id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _keep.Add(deleting); // 次の起動でやり直す
            }
        }
    }

    /// <summary>削除しきれなかったフォルダと、強制終了などで残った、1日以上前の取り込み途中のフォルダを消す。</summary>
    public void DeleteAbandoned()
    {
        try
        {
            if (!Directory.Exists(assetsFolder)) return;
            foreach (var folder in Directory.EnumerateDirectories(assetsFolder, DeletingPrefix + "*").Where(f => !_keep.Contains(f))) TryDelete(folder);
            foreach (var folder in Directory.EnumerateDirectories(assetsFolder, StagingPrefix + "*"))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-1)) FolderTree.Delete(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 次回に回す
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 調べている間にドライブが外れたときなど。次の起動でやり直す
        }
    }

}

/// <summary>フォルダの中身の列挙・移動・削除。リンク（シンボリックリンクとジャンクション）の先には入らない。</summary>
internal static class FolderTree
{
    // クラウドのファイルなどもReparsePointを持つため、属性だけではリンクと決めない
    public static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is not null;

    /// <summary>ファイルへのリンクは、そのまま1件として含める。</summary>
    public static IEnumerable<FileInfo> Files(string folder, bool ignoreInaccessible = false) =>
        Enumerate(folder, ignoreInaccessible, info => info is FileInfo).Cast<FileInfo>();

    public static IEnumerable<DirectoryInfo> Folders(string folder) => Enumerate(folder, false, info => info is DirectoryInfo && !IsLink(info)).Cast<DirectoryInfo>();

    public static List<string> Links(string folder) => Enumerate(folder, false, IsLink).Select(i => i.FullName).ToList();

    private static IEnumerable<FileSystemInfo> Enumerate(string folder, bool ignoreInaccessible, Func<FileSystemInfo, bool> include) =>
        new FileSystemEnumerable<FileSystemInfo>(folder, (ref FileSystemEntry e) => e.ToFileSystemInfo(),
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = ignoreInaccessible, AttributesToSkip = FileAttributes.None })
        {
            ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0 || !IsLink(e.ToFileSystemInfo()),
        }.Where(include);

    public static void Delete(string folder)
    {
        if (!Directory.Exists(folder)) return;
        // 読み取り専用のままだとWindowsで削除に失敗する。リンクの属性は変えない（先にあるファイルが変わるため）
        if (!IsLink(new DirectoryInfo(folder)))
            foreach (var file in Files(folder).Where(f => !IsLink(f))) file.Attributes = FileAttributes.Normal;
        Directory.Delete(folder, true); // リンクはリンクだけが消える
    }

    /// <summary>フォルダの名前を変える。書き込んだ直後は、ウイルス対策ソフトなどが開いていて失敗することがあるため、少しの間やり直す。</summary>
    public static void Move(string from, string to)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 10 && Directory.Exists(from) && !Path.Exists(to))
            {
                Thread.Sleep(300);
            }
        }
    }
}
