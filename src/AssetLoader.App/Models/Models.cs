using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AssetLoader.Models;

public enum StorageMode { Copy, Reference }

/// <summary>unitypackage内の1アセット。</summary>
public sealed record PackageEntry(string Guid, string Path, string ContentHash);

public sealed partial class AssetFile(string name, string size, params PackageEntry[] entries) : ObservableObject
{
    public string Name { get; } = name;
    public string Size { get; } = size;
    public IReadOnlyList<PackageEntry> Entries { get; } = entries;
    public bool IsPackage => Name.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase);

    /// <summary>インポートリストに入っているか。</summary>
    [ObservableProperty] private bool _isQueued;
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
