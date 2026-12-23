using Avalonia.Media;

namespace AssetLoader.Models;

public enum StorageMode { Copy, Reference }

public sealed record AssetFile(string Name, string Size)
{
    public bool IsPackage => Name.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase);
}

public sealed class Asset
{
    public required string Title { get; init; }
    public required string Shop { get; init; }
    public required string Category { get; init; }
    public required string Tint { get; init; }
    public int? BoothId { get; init; }
    public StorageMode Storage { get; init; }
    public string Memo { get; init; } = "";
    public IReadOnlyList<string> Avatars { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<AssetFile> Files { get; init; } = [];

    public IBrush Thumbnail => Brush.Parse(Tint);
    public string BoothLabel => BoothId is { } id ? $"BOOTH {id}" : "BOOTH情報なし";
    public string StorageLabel => Storage == StorageMode.Copy ? "管理フォルダに保存" : "元の場所を参照";
    public bool HasAvatars => Avatars.Count > 0;
    public bool HasMemo => Memo.Length > 0;
}

public sealed record CategoryItem(string Name, int Count);

public sealed record BoothCandidate(int Id, string Name, string Shop, string Category)
{
    public string Detail => $"{Shop}　/　ID {Id}";
}
