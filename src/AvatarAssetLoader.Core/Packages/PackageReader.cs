using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core.Packages;

/// <summary>
/// unitypackage（gzip圧縮のtar）を読む。中身は「GUID/asset」「GUID/asset.meta」「GUID/pathname」などの並び。
/// </summary>
public static partial class PackageReader
{
    private const int MaxPathnameBytes = 64 * 1024; // 保存先を書くだけなので、正しいものは数百バイトに収まる

    private const int MaxHeaderBytes = 1024 * 1024; // 項目の見出しと長い名前。正しいものは数キロバイトに収まる

    public static Task<UnityPackage> ReadAsync(string filePath, CancellationToken ct = default) =>
        Task.Run(() => Read(filePath, ct), ct);

    private static UnityPackage Read(string filePath, CancellationToken ct)
    {
        var name = Path.GetFileName(filePath);
        try
        {
            var info = new FileInfo(filePath);
            var parts = new Dictionary<string, Parts>();

            foreach (var (guid, part, entry) in Entries(filePath, ct))
            {
                if (!parts.TryGetValue(guid, out var p)) parts[guid] = p = new Parts();
                switch (part)
                {
                    case "asset": p.AssetHash = Hash(entry); break;
                    case "asset.meta": p.MetaHash = Hash(entry); break;
                    case "pathname": p.Path = ReadFirstLine(entry); break;
                }
            }

            var assets = parts.Where(x => x.Value.Path is not null)
                .Select(x => new PackageAsset(x.Key, CheckPath(x.Value.Path!, name), x.Value.AssetHash is null, $"{x.Value.AssetHash}:{x.Value.MetaHash}"))
                .ToList();

            if (assets.Count == 0) throw new PackageException($"「{name}」にUnityのアセットが見つかりません。");
            return new UnityPackage(filePath, info.Length, info.LastWriteTimeUtc, assets);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException)
        {
            throw new PackageException($"「{name}」を読み取れません。ファイルが破損しているか、他のアプリで使用中の可能性があります。", ex);
        }
    }

    /// <summary>
    /// GUIDフォルダ配下のファイルだけを順に返す。entryの中身は次へ進むまでに読む必要がある。
    /// 最後まで読むと、gzipのCRCも確かめる。
    /// </summary>
    internal static IEnumerable<(string Guid, string Part, TarEntry Entry)> Entries(string filePath, CancellationToken ct)
    {
        using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var limited = new LimitedStream(gzip);
        using var tar = new TarReader(limited, leaveOpen: true);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        TarEntry? previous = null;
        while (Next(tar, limited, previous) is { } entry)
        {
            previous = entry;
            ct.ThrowIfCancellationRequested();
            if (entry.EntryType == TarEntryType.Directory) continue;
            // 古い形式では、フォルダを「/」で終わる空のファイルとして書く
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && entry.Length == 0 && entry.Name.EndsWith('/')) continue;

            // 読み飛ばしたり、片方だけを調べたりした項目も、Unityは読むかもしれない。そのため、紛らわしいものは受け付けない
            var match = EntryRegex().Match(entry.Name);
            if (!match.Success)
            {
                if (GuidFolderRegex().IsMatch(entry.Name)) throw new InvalidDataException($"Unexpected entry name: {entry.Name}");
                continue;
            }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) throw new InvalidDataException($"Unexpected entry type: {entry.EntryType}");

            var (guid, part) = (match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value);
            if (!seen.Add($"{guid}/{part}")) throw new InvalidDataException($"Duplicate entry: {guid}/{part}");
            yield return (guid, part, entry);
        }

        // tarの終わりで読むのをやめると、gzipの末尾にあるCRCが確かめられず、中身が壊れていても気付けない
        var rest = new byte[81920];
        while (gzip.Read(rest) > 0) ct.ThrowIfCancellationRequested();
    }

    // TarReaderは長い名前を丸ごとメモリに読むため、細工されたファイルではメモリが足りなくなる。中身は先に読み終え、見出しだけに上限を付ける
    private static TarEntry? Next(TarReader tar, LimitedStream stream, TarEntry? previous)
    {
        previous?.DataStream?.CopyTo(Stream.Null);
        stream.Remaining = MaxHeaderBytes;
        try { return tar.GetNextEntry(); }
        catch (OutOfMemoryException ex) { throw new InvalidDataException("The entry header is too large.", ex); }
        finally { stream.Remaining = long.MaxValue; }
    }

    private sealed class LimitedStream(Stream inner) : Stream
    {
        public long Remaining { get; set; } = long.MaxValue;

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            if ((Remaining -= read) < 0) throw new InvalidDataException("The entry header is too large.");
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static string Hash(TarEntry entry) =>
        Convert.ToHexString(entry.DataStream is { } s ? SHA256.HashData(s) : SHA256.HashData([]));

    // pathnameの2行目以降には保存先ではない値が入ることがある
    private static string ReadFirstLine(TarEntry entry)
    {
        if (entry.DataStream is null) return "";
        if (entry.Length > MaxPathnameBytes) throw new InvalidDataException($"The pathname is too long: {entry.Length}");
        using var reader = new StreamReader(entry.DataStream, leaveOpen: true);
        return reader.ReadLine()?.Trim() ?? "";
    }

    private static string CheckPath(string path, string packageName)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.Contains(':') || normalized.Split('/').Contains(".."))
            throw new PackageException($"「{packageName}」に不正な保存先が含まれています: {path}");
        return normalized;
    }

    private sealed class Parts
    {
        public string? AssetHash, MetaHash, Path;
    }

    [GeneratedRegex(@"^(?:\./)?([0-9a-fA-F]{32})/([^/]+)$")]
    private static partial Regex EntryRegex();

    [GeneratedRegex(@"(?:^|[/\\])[0-9a-fA-F]{32}[/\\]")]
    private static partial Regex GuidFolderRegex();
}
