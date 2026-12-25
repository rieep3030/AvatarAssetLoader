using System.Formats.Tar;
using System.IO.Compression;

namespace AvatarAssetLoader.Core.Packages;

/// <summary>計画に従い、複数のunitypackageを1つにまとめる。元のファイルは変更しない。</summary>
public static class PackageMerger
{
    private const string Prefix = "merged-";
    private const long MemoryLimit = 32 * 1024 * 1024;

    /// <summary>読み取った後に元のファイルが消えたり変わったりしていれば、PackageExceptionにする。</summary>
    /// <returns>作成したファイルのパス。1件だけの場合は元のファイルのパス。</returns>
    public static Task<string> MergeAsync(MergePlan plan, string outputFolder, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (plan.Packages.Count > 1) return Merge(plan, outputFolder, ct);
            CheckUnchanged(plan.Packages[0]);
            return plan.Packages[0].FilePath;
        }, ct);

    private static void CheckUnchanged(UnityPackage package)
    {
        var now = new FileInfo(package.FilePath);
        if (!now.Exists) throw new PackageException($"「{package.Name}」が見つかりません。移動や削除をしていないか確認して、リストに入れ直してください。");
        if (now.Length != package.Length || now.LastWriteTimeUtc != package.LastWriteTimeUtc)
            throw new PackageException($"「{package.Name}」が途中で変更されたようです。リストに入れ直してください。");
    }

    private static string Merge(MergePlan plan, string outputFolder, CancellationToken ct)
    {
        Directory.CreateDirectory(outputFolder);
        var output = Path.Combine(outputFolder, $"{Prefix}{DateTime.Now:yyyyMMdd-HHmmss-fff}.unitypackage");
        var working = output + ".tmp";
        try
        {
            using (var file = new FileStream(working, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            using (var tar = new TarWriter(gzip, TarEntryFormat.Ustar))
            {
                for (var i = 0; i < plan.Packages.Count; i++) Copy(plan, i, tar, outputFolder, ct);
            }
            File.Move(working, output);
            return output;
        }
        catch (Exception ex)
        {
            File.Delete(working);
            if (ex is ArgumentException) // 項目の名前が長すぎるなど、tarに書けないもの
                throw new PackageException("結合できない形式のパッケージが含まれています。1件ずつ読み込んでください。", ex);
            if (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException)
                throw new PackageException($"結合に失敗しました。空き容量と元のファイルを確認してください。（{ex.Message}）", ex);
            throw;
        }
    }

    private static void Copy(MergePlan plan, int index, TarWriter tar, string outputFolder, CancellationToken ct)
    {
        var package = plan.Packages[index];
        CheckUnchanged(package);

        var folders = new HashSet<string>();
        foreach (var (guid, part, entry) in PackageReader.Entries(package.FilePath, ct))
        {
            if (!plan.Uses(index, guid)) continue;
            if (folders.Add(guid)) tar.WriteEntry(new UstarTarEntry(TarEntryType.Directory, guid + "/"));

            using var content = Buffer(entry, outputFolder);
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, $"{guid}/{part}")
            {
                DataStream = content,
                ModificationTime = entry.ModificationTime,
            });
        }
    }

    // TarWriterはシークできない入力を受け付けないため、いったん溜める。大きいものはメモリではなくディスクに置く
    private static Stream Buffer(TarEntry entry, string folder)
    {
        Stream buffer = entry.Length <= MemoryLimit
            ? new MemoryStream((int)entry.Length)
            : new FileStream(Path.Combine(folder, $"{Prefix}{Guid.NewGuid():N}.part"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose);
        try
        {
            entry.DataStream?.CopyTo(buffer);
            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>1日以上前に作った結合ファイルを消す。Unityが読み終える時点を検知できないため、起動時に呼ぶ。</summary>
    public static void DeleteOld(string outputFolder)
    {
        if (!Directory.Exists(outputFolder)) return;
        foreach (var file in Directory.EnumerateFiles(outputFolder, Prefix + "*"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 使用中なら次回に回す
            }
        }
    }
}
