using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace AvatarAssetLoader.Core.Library;

/// <summary>zip・rar・7zの展開。</summary>
public static class ArchiveExtractor
{
    private static readonly string[] Extensions = [".zip", ".rar", ".7z"];
    private static readonly HashSet<string> ReservedNames = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })], StringComparer.OrdinalIgnoreCase);

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;

    public static bool IsArchive(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>圧縮ファイルの中身をfolderへ展開する。途中で失敗した場合の後始末は呼び出し側で行う。</summary>
    public static void Extract(string archivePath, string folder, Action<string> onFile, CancellationToken ct)
    {
        var name = Path.GetFileName(archivePath);
        try
        {
            var options = new ReaderOptions { ArchiveEncoding = new ArchiveEncoding { CustomDecoder = (bytes, index, count, _) => DecodeName(bytes, index, count) } };
            using var archive = ArchiveFactory.Open(archivePath, options);

            var entries = archive.Entries.ToList();
            if (entries.Any(e => e.IsEncrypted))
                throw PasswordRequired(name);

            var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            CheckFreeSpace(root, entries.Sum(e => Math.Max(0, e.Size)), name);

            // 1つにまとめて圧縮された形式（solid）は、先頭から順に読まないと極端に遅くなる
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry()) Write(reader.Entry, reader.OpenEntryStream);
            }
            else
            {
                foreach (var entry in entries) Write(entry, entry.OpenEntryStream);
            }

            void Write(IEntry entry, Func<Stream> open)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory || entry.LinkTarget is not null || ToSafePath(entry.Key ?? "", name) is not { } relative) return;

                var target = Unique(Path.Combine(root, relative));
                if (!Path.GetFullPath(target).StartsWith(root, StringComparison.Ordinal))
                    throw new LibraryException($"「{name}」に、展開先の外を指すファイルが含まれているため中止しました。");

                onFile(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var input = open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                    CopyStream(input, output, ct);
                if (entry.LastModifiedTime is { Year: >= 1980 } time) File.SetLastWriteTime(target, time);
            }
        }
        catch (CryptographicException ex) // ファイル名まで暗号化されている場合は、開く時点で失敗する
        {
            throw PasswordRequired(name, ex);
        }
        catch (Exception ex) when (ex is SharpCompressException or InvalidDataException or InvalidOperationException or NotSupportedException or EndOfStreamException or IndexOutOfRangeException or ArgumentException)
        {
            throw new LibraryException($"「{name}」を展開できませんでした。ファイルが壊れているか、対応していない形式のようです。", ex);
        }
    }

    private static LibraryException PasswordRequired(string name, Exception? inner = null) =>
        new($"「{name}」にはパスワードが付いています。お手数ですが、展開してからフォルダで登録してください。", inner);

    // 日本語Windowsで作られたzipはShift_JIS、それ以外はUTF-8のことが多い。UTF-8として正しければUTF-8とみなす
    private static string DecodeName(byte[] bytes, int index, int count)
    {
        try
        {
            return StrictUtf8.GetString(bytes, index, count);
        }
        catch (DecoderFallbackException)
        {
            return ShiftJis.GetString(bytes, index, count);
        }
    }

    /// <summary>Windowsで作れる相対パスにする。macOSの管理用ファイルはnull。</summary>
    private static string? ToSafePath(string key, string archiveName)
    {
        var parts = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        if (parts.Contains("..")) throw new LibraryException($"「{archiveName}」に、展開先の外を指すファイルが含まれているため中止しました。");
        if (parts.Length == 0 || parts[0] == "__MACOSX" || parts[^1] == ".DS_Store") return null;
        return Path.Combine(parts.Select(SafeName).ToArray());
    }

    private static string SafeName(string name)
    {
        var safe = string.Concat(name.Select(c => c < ' ' || "<>:\"|?*".Contains(c) ? '_' : c)).TrimEnd(' ', '.');
        if (safe.Length == 0) return "_";
        return ReservedNames.Contains(safe.Split('.')[0]) ? "_" + safe : safe;
    }

    internal static string Unique(string path)
    {
        var candidate = path;
        for (var i = 2; File.Exists(candidate) || Directory.Exists(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
        return candidate;
    }

    internal static void CheckFreeSpace(string folder, long needed, string name)
    {
        var free = new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        if (needed > free)
            throw new LibraryException($"「{name}」の保存には約{needed / 1024 / 1024:N0} MB必要ですが、空きが約{free / 1024 / 1024:N0} MBしかありません。");
    }

    internal static void CopyStream(Stream input, Stream output, CancellationToken ct)
    {
        var buffer = new byte[1 << 20];
        while (input.Read(buffer) is > 0 and var read)
        {
            ct.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
        }
    }
}
