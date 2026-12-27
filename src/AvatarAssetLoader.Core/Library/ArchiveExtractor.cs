using System.Buffers.Binary;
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

    private const int MaxNameLength = 240; // Windowsの上限は255文字。同名のときに付ける番号の分を残す
    private const long FreeSpaceMargin = 1L << 30;
    private const long SpaceCheckInterval = 64L << 20;
    private static readonly TimeSpan CancelWait = TimeSpan.FromSeconds(3);

    public static bool IsArchive(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>圧縮ファイルの中身をfolderへ展開する。途中で失敗した場合の後始末は呼び出し側で行う。</summary>
    public static void Extract(string archivePath, string folder, Action<string> onFile, CancellationToken ct)
    {
        // 壊れたファイルでは、SharpCompressの中の処理が終わらないことがある。外から止める方法がないため、取り消し後は少しだけ待って先へ進む
        var work = Task.Factory.StartNew(() => ExtractCore(archivePath, folder, onFile, ct), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var finished = ((IAsyncResult)work).AsyncWaitHandle;
        if (WaitHandle.WaitAny([finished, ct.WaitHandle]) != 0 && !finished.WaitOne(CancelWait)) throw new OperationCanceledException(ct);
        work.GetAwaiter().GetResult();
    }

    private static void ExtractCore(string archivePath, string folder, Action<string> onFile, CancellationToken ct)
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
            CheckFreeSpace(root, TotalSize(entries), name);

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

                var target = Unique(AvoidFiles(root, relative));
                if (!Path.GetFullPath(target).StartsWith(root, StringComparison.Ordinal))
                    throw new LibraryException($"「{name}」に展開先フォルダの外を指すファイルが含まれているため、展開を中止しました。") { AbortsImport = true };

                onFile(relative);
                // zipは、開くと項目の先頭にある値に差し替わる。空き容量の確認に使った、一覧のほうの値と照らす
                var (size, crc) = (HasSize(entry) ? entry.Size : (long?)null, GetCrc(entry));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var input = open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                    CopyEntry(input, output, size, crc, root, name, ct);
                if (entry.LastModifiedTime is { Year: >= 1980 } time) File.SetLastWriteTime(target, time);
            }
        }
        catch (CryptographicException ex) // ファイル名まで暗号化されている場合は、開く時点で失敗する
        {
            throw PasswordRequired(name, ex);
        }
        // 壊れ方によってさまざまな例外が出るため、取り消しとディスク側の失敗以外は、すべて壊れているとみなす
        catch (Exception ex) when (ex is EndOfStreamException or not (OperationCanceledException or LibraryException or IOException or UnauthorizedAccessException))
        {
            throw Broken(name, ex);
        }
    }

    private static LibraryException Broken(string name, Exception? inner = null) =>
        new($"「{name}」を展開できませんでした。ファイルが破損しているか、未対応の形式である可能性があります。", inner);

    // rarは、大きさが不明な項目をlong.MaxValueとして返す
    private static bool HasSize(IEntry entry) => entry.Size is >= 0 and < long.MaxValue;

    private static long TotalSize(IEnumerable<IEntry> entries)
    {
        var total = 0L;
        foreach (var entry in entries.Where(HasSize)) total = entry.Size > long.MaxValue - total ? long.MaxValue : total + entry.Size;
        return total;
    }

    // 書かれている大きさとCRCに合わなければ、壊れているとみなす。大きさが不明なら、空き容量を使い切る前に止める
    private static void CopyEntry(Stream input, Stream output, long? size, uint? expectedCrc, string folder, string name, CancellationToken ct)
    {
        var buffer = new byte[1 << 20];
        var (written, crc, nextCheck) = (0L, Crc32.Start, SpaceCheckInterval);
        while (input.Read(buffer) is > 0 and var read)
        {
            ct.ThrowIfCancellationRequested();
            if (read > size - written) throw Broken(name);
            written += read;
            if (size is null && written >= nextCheck)
            {
                if (GetFreeSpace(folder) < FreeSpaceMargin) throw new LibraryException($"「{name}」の展開中に、保存場所の空き容量が足りなくなったため中止しました。") { AbortsImport = true };
                nextCheck += SpaceCheckInterval;
            }
            crc = Crc32.Append(crc, buffer.AsSpan(0, read));
            output.Write(buffer, 0, read);
        }
        if (size is not null && written != size) throw Broken(name);
        if (expectedCrc is not null && Crc32.Finish(crc) != expectedCrc) throw Broken(name);
    }

    // CRCを持たない形式では0か例外になる。分割されたrarでは、途中の部分だけのCRCが入っていることがある
    private static uint? GetCrc(IEntry entry)
    {
        if (entry.IsSplitAfter) return null;
        try
        {
            return entry.Crc is not 0 and var crc ? (uint)crc : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return null;
        }
    }

    private static LibraryException PasswordRequired(string name, Exception? inner = null) =>
        new($"「{name}」はパスワードで保護されています。ファイルを展開し、展開先のフォルダを登録してください。", inner);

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
        if (parts.Contains("..")) throw new LibraryException($"「{archiveName}」に展開先フォルダの外を指すファイルが含まれているため、展開を中止しました。") { AbortsImport = true };
        if (parts.Length == 0 || parts[0] == "__MACOSX" || parts[^1] == ".DS_Store") return null;
        return Path.Combine(parts.Select(SafeName).ToArray());
    }

    internal static string SafeName(string name)
    {
        var safe = string.Concat(name.Select(c => c < ' ' || "<>:\"|?*".Contains(c) ? '_' : c)).TrimEnd(' ', '.');
        if (safe.Length == 0) return "_";
        if (ReservedNames.Contains(safe.Split('.')[0])) safe = "_" + safe;
        return Shorten(safe);
    }

    private static string Shorten(string name)
    {
        if (name.Length <= MaxNameLength) return name;
        var extension = Path.GetExtension(name) is { Length: <= 20 } e ? e : "";
        var end = MaxNameLength - extension.Length;
        if (char.IsHighSurrogate(name[end - 1])) end--; // 絵文字などを途中で切らない
        return name[..end].TrimEnd(' ', '.') + extension;
    }

    // 途中のフォルダと同じ名前のファイルがすでにあれば、フォルダに番号を付ける
    private static string AvoidFiles(string root, string relative)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar);
        var folder = root;
        foreach (var part in parts[..^1])
        {
            var candidate = Path.Combine(folder, part);
            for (var i = 2; File.Exists(candidate); i++) candidate = Path.Combine(folder, $"{part} ({i})");
            folder = candidate;
        }
        return Path.Combine(folder, parts[^1]);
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
        if (GetFreeSpace(folder) is { } free && needed > free)
            throw new LibraryException($"「{name}」の保存には約{needed / 1024 / 1024:N0} MBの空き容量が必要です。現在の空き容量は約{free / 1024 / 1024:N0} MBです。") { AbortsImport = true };
    }

    /// <summary>空き容量。ネットワーク上の場所（\\で始まる）などで調べられないときはnull。足りなければ、書き込みの失敗として扱う。</summary>
    public static long? GetFreeSpace(string folder)
    {
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)) return null;
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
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

/// <summary>zip・rar・7zで使われるCRC-32。.NETには公開されたものがない。</summary>
internal static class Crc32
{
    public const uint Start = uint.MaxValue;
    private static readonly uint[] Table = CreateTable();

    // 8バイトずつまとめて計算するための表。1バイトずつより数倍速い
    private static uint[] CreateTable()
    {
        var table = new uint[8 * 256];
        for (var i = 0u; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? value >> 1 ^ 0xEDB88320 : value >> 1;
            table[i] = value;
        }
        for (var i = 256; i < table.Length; i++) table[i] = table[i - 256] >> 8 ^ table[table[i - 256] & 0xFF];
        return table;
    }

    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        var t = Table;
        for (; data.Length >= 8; data = data[8..])
        {
            var low = crc ^ BinaryPrimitives.ReadUInt32LittleEndian(data);
            var high = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = t[0x700 + (low & 0xFF)] ^ t[0x600 + (low >> 8 & 0xFF)] ^ t[0x500 + (low >> 16 & 0xFF)] ^ t[0x400 + (low >> 24)]
                ^ t[0x300 + (high & 0xFF)] ^ t[0x200 + (high >> 8 & 0xFF)] ^ t[0x100 + (high >> 16 & 0xFF)] ^ t[high >> 24];
        }
        foreach (var b in data) crc = crc >> 8 ^ t[(crc ^ b) & 0xFF];
        return crc;
    }

    public static uint Finish(uint crc) => ~crc;
}
