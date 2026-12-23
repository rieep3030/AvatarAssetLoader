using AssetLoader.Core.Library;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AssetLoader.ViewModels;

public sealed record CategoryItem(string Name, int Count);

/// <summary>一覧と詳細に表示するアセット。</summary>
public sealed class AssetItem(Asset asset, int categoryIndex)
{
    private static readonly IBrush[] Tints = [.. new[] { "#4F7CAC", "#2F8F83", "#7A6BA8", "#A4574F", "#B5772E", "#5E6B73", "#3D7FA6", "#6B7F3A" }.Select(Brush.Parse)];

    public Asset Asset { get; } = asset;
    public AssetInfo Info => Asset.Info;
    public IBrush Thumbnail { get; } = Tints[Math.Max(0, categoryIndex) % Tints.Length];
    public string BoothLabel => Info.BoothId is { } id ? $"BOOTH {id}" : "BOOTH情報なし";
    public string StorageLabel => Asset.Storage == StorageMode.Copy ? "管理フォルダに保存" : $"元の場所を参照: {Asset.ReferencePath}";
    public bool IsReference => Asset.Storage == StorageMode.Reference;
    public bool HasShop => Info.Shop.Length > 0;
    public bool HasAvatars => Info.Avatars.Count > 0;
    public bool HasMemo => Info.Memo.Length > 0;

    /// <summary>検索語がすべて、いずれかの項目に含まれるか。</summary>
    public bool Matches(IEnumerable<string> words)
    {
        string[] fields = [Info.Title, Info.Shop, Info.Memo, Info.AvatarName ?? "", Info.BoothId?.ToString() ?? "", .. Info.Tags, .. Info.Avatars];
        return words.All(w => fields.Any(f => f.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    public bool IsFor(string avatar) => Info.Avatars.Append(Info.AvatarName).Contains(avatar, StringComparer.OrdinalIgnoreCase);
}

public sealed partial class FileItem(AssetFile file) : ObservableObject
{
    public AssetFile File { get; } = file;
    public string Name => File.Name;
    public string Detail => $"{(File.Length < 1024 * 1024 ? $"{File.Length / 1024d:0.0} KB" : $"{File.Length / 1024d / 1024d:0.0} MB")}　{Path.GetDirectoryName(File.RelativePath)}";

    /// <summary>インポートリストに入っているか。</summary>
    [ObservableProperty] private bool _isQueued;
}
