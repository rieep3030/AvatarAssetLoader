using System.Security.Cryptography;

namespace AvatarAssetLoader.Core.Library;

/// <summary>コピーし終えたファイル。元を消す前に、変わっていないかを確かめるために使う。</summary>
public sealed record MovedFile(string RelativePath, long Length, DateTime LastWriteUtc);

/// <param name="Percent">全体に対する進み具合。</param>
public sealed record MoveProgress(double Percent, string FileName);

/// <summary>
/// 管理フォルダの中身を別の場所へ移す。コピーと照合がすべて終わるまで元の場所には触れない。
/// </summary>
public static class AssetFolderMover
{
    private const string WorkingName = ".moving-assets";

    /// <summary>選んだフォルダの中に作る、実体の置き場所。選んだフォルダにある他のファイルと混ざらないようにする。</summary>
    public static string TargetIn(string selectedFolder) => Path.Combine(Path.GetFullPath(selectedFolder), "AvatarAssetLoader", "assets");

    /// <summary>保存場所全体の容量。</summary>
    public static long GetSize(string folder, CancellationToken ct = default) => Directory.Exists(folder) ? Sum(Files(folder), ct) : 0;

    /// <summary>アセット1件の容量。「.」で始まるものも、アセットの中身として数える。</summary>
    public static long GetAssetSize(string folder, CancellationToken ct = default) => Sum(FolderTree.Files(folder), ct);

    private static long Sum(IEnumerable<FileInfo> files, CancellationToken ct)
    {
        var size = 0L;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            size += file.Length;
        }
        return size;
    }

    // 取り込み途中で残ったフォルダは移さない。削除している途中のフォルダもあり、読んでいる間に消えるため、中にも入らない
    private static IEnumerable<FileInfo> Files(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles().Where(f => !f.Name.StartsWith('.'))
            .Concat(AssetFolders(folder).Where(d => !FolderTree.IsLink(d)).SelectMany(d => FolderTree.Files(d.FullName)));

    private static IEnumerable<DirectoryInfo> AssetFolders(string folder) => new DirectoryInfo(folder).EnumerateDirectories().Where(d => !d.Name.StartsWith('.'));

    private static IEnumerable<DirectoryInfo> Folders(string folder) =>
        AssetFolders(folder).Where(d => !FolderTree.IsLink(d)).SelectMany(d => FolderTree.Folders(d.FullName).Prepend(d));

    /// <summary>移し終えるまでのコピー先。強制終了すると残る。</summary>
    internal static string WorkingFolder(string to) => Path.Combine(Path.GetDirectoryName(to)!, WorkingName);

    /// <summary>移せない場合は理由を返す。</summary>
    public static string? Check(string from, string to)
    {
        if (IsSameOrInside(to, from) || IsSameOrInside(from, to)) return "現在の保存場所と重なっています。同じフォルダや、その親フォルダ・子フォルダは指定できません。";
        if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any()) return $"移動先にはすでにファイルまたはフォルダがあります。別のフォルダを選んでください。\n{to}";
        return null;
    }

    /// <summary>コピーして照合する。失敗や取り消しでは、移動先に作った分だけを消す。</summary>
    public static Task<IReadOnlyList<MovedFile>> CopyAsync(string from, string to, IProgress<MoveProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Copy(from, to, progress, ct), ct);

    private static IReadOnlyList<MovedFile> Copy(string from, string to, IProgress<MoveProgress>? progress, CancellationToken ct)
    {
        if (Check(from, to) is { } problem) throw new LibraryException(problem);

        // 途中で強制終了しても移動先を使い始めないよう、終わるまで別の名前にしておく
        var working = WorkingFolder(to);
        try
        {
            FolderTree.Delete(working);
            // リンクは同じものを作り直せるとは限らず、先のファイルまでコピーすると重複や無限の繰り返しになる
            if (Directory.Exists(from) && AssetFolders(from).Concat(Folders(from).SelectMany(f => f.EnumerateDirectories())).FirstOrDefault(FolderTree.IsLink) is { } link)
                throw new LibraryException($"管理フォルダ内に別の場所へのリンクがあるため、移動できません。リンクを削除してからやり直してください。\n{link.FullName}");
            Directory.CreateDirectory(working);
            var files = Directory.Exists(from) ? Files(from).ToList() : [];
            var total = files.Sum(f => f.Length);
            ArchiveExtractor.CheckFreeSpace(working, total, "管理フォルダ");

            var moved = new List<MovedFile>();
            long done = 0;
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(from, file.FullName);
                progress?.Report(new MoveProgress(total == 0 ? 0 : done * 100d / total, file.Name));
                var before = new MovedFile(relative, file.Length, file.LastWriteTimeUtc);
                CopyAndVerify(file.FullName, Path.Combine(working, relative), ct);
                file.Refresh();
                if (file.Length != before.Length || file.LastWriteTimeUtc != before.LastWriteUtc) throw new LibraryException($"「{file.Name}」がコピー中に変更されました。使用中のアプリを閉じてから、やり直してください。");
                moved.Add(before);
                done += file.Length;
            }

            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(to)) Directory.Delete(to); // Checkで空と確認済み
            FolderTree.Move(working, to);
            return moved;
        }
        catch (Exception ex)
        {
            try
            {
                FolderTree.Delete(working);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // 消せなくても次回の開始時に消す。元の失敗の理由を優先して伝える
            }
            if (ex is IOException or UnauthorizedAccessException) throw new LibraryException($"移動できませんでした。元の場所のファイルはそのままです。（{ex.Message}）", ex);
            throw;
        }
    }

    private static void CopyAndVerify(string source, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        byte[] expected;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
            var buffer = new byte[1 << 20];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
            }
            output.Flush(flushToDisk: true);
            expected = hash.GetHashAndReset();
        }

        using (var written = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            if (!SHA256.HashData(written).AsSpan().SequenceEqual(expected))
                throw new LibraryException($"「{Path.GetFileName(source)}」を正しくコピーできませんでした。移動先のドライブを確認してください。");
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
    }

    /// <summary>移し終えた元のファイルを消す。コピー後に増えたり変わったりしたファイルは残す。</summary>
    /// <param name="checkTime">日時も照らすか。移動先のコピーを消すときは、ドライブの形式によって日時が丸められるため照らさない。</param>
    /// <returns>消さずに残したファイルの数。</returns>
    public static Task<int> DeleteOldAsync(string from, IReadOnlyList<MovedFile> moved, bool checkTime = true) => Task.Run(() =>
    {
        try
        {
            // コピーした後にフォルダがリンクへ置き換わっていても、先のファイルには触れない
            var existing = Directory.Exists(from) ? Files(from).Select(f => Path.GetRelativePath(from, f.FullName)).ToHashSet() : [];
            foreach (var file in moved.Where(m => existing.Contains(m.RelativePath)))
            {
                var info = new FileInfo(Path.Combine(from, file.RelativePath));
                if (!info.Exists || info.Length != file.Length || (checkTime && info.LastWriteTimeUtc != file.LastWriteUtc)) continue;
                if (!FolderTree.IsLink(info)) info.Attributes = FileAttributes.Normal; // 読み取り専用のままだとWindowsで削除に失敗する
                info.Delete();
            }
            if (!Directory.Exists(from)) return 0;
            foreach (var folder in Folders(from).Select(f => f.FullName).OrderByDescending(f => f.Length).Append(from))
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            return Directory.Exists(from) ? Files(from).Count() : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"元のファイルの一部を削除できませんでした。Unityなどで使用中でないか確認してください。（{ex.Message}）", ex);
        }
    });

    internal static bool IsSameOrInside(string path, string parent)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(path));
        return relative == "." || (relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
