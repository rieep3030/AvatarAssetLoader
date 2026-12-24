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
            throw new PackageException($"「{name}」を読み取れません。ファイルが壊れているか、使用中の可能性があります。", ex);
        }
    }

    /// <summary>GUIDフォルダ配下のファイルだけを順に返す。entryの中身は次へ進むまでに読む必要がある。</summary>
    internal static IEnumerable<(string Guid, string Part, TarEntry Entry)> Entries(string filePath, CancellationToken ct)
    {
        using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);

        while (tar.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;

            var match = EntryRegex().Match(entry.Name);
            if (match.Success) yield return (match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value, entry);
        }
    }

    private static string Hash(TarEntry entry) =>
        Convert.ToHexString(entry.DataStream is { } s ? SHA256.HashData(s) : SHA256.HashData([]));

    // pathnameの2行目以降には保存先ではない値が入ることがある
    private static string ReadFirstLine(TarEntry entry)
    {
        if (entry.DataStream is null) return "";
        using var reader = new StreamReader(entry.DataStream);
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
}
