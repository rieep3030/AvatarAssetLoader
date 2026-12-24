using AvatarAssetLoader.Core.Library;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;

namespace AvatarAssetLoader.ViewModels;

/// <summary>左の欄に出すカテゴリ。</summary>
/// <param name="assets">開いたときに下へ並べるアセット。「すべて」は重複するため空にする。</param>
public sealed partial class CategoryItem(string name, int count, bool isPinned = false, IReadOnlyList<AssetItem>? assets = null) : ObservableObject
{
    public string Name { get; } = name;
    public int Count { get; } = count;
    public bool IsPinned { get; } = isPinned;
    public IReadOnlyList<AssetItem> Assets { get; } = assets ?? [];

    [ObservableProperty] private bool _isExpanded;

    /// <summary>並べ替えのためにつかんでいるか。</summary>
    [ObservableProperty] private bool _isDragging;
}

/// <summary>左の欄に出す対応アバター。</summary>
public sealed record AvatarItem(string Name, bool IsPinned = false);

/// <summary>一覧と詳細に表示するアセット。</summary>
public sealed partial class AssetItem(Asset asset, int color) : ObservableObject
{
    private static readonly IBrush[] Tints = [.. new[] { "#4F7CAC", "#2F8F83", "#7A6BA8", "#A4574F", "#B5772E", "#5E6B73", "#3D7FA6", "#6B7F3A" }.Select(Brush.Parse)];

    public Asset Asset { get; } = asset;
    public AssetInfo Info => Asset.Info;
    public IBrush Thumbnail { get; } = Tints[Math.Max(0, color) % Tints.Length];

    /// <summary>BOOTHの代表画像。なければカテゴリの色を出す。</summary>
    [ObservableProperty] private Bitmap? _image;

    public bool HasBooth => Info.BoothId is not null;
    public string BoothLabel => Info.BoothId is { } id ? $"BOOTH {id}" : "BOOTH情報なし";
    public string StorageLabel => Asset.Storage == StorageMode.Copy ? "管理フォルダに保存" : $"元の場所を参照: {Asset.ReferencePath}";
    public bool IsReference => Asset.Storage == StorageMode.Reference;
    public bool HasShop => Info.Shop.Length > 0;
    public bool HasAvatars => Info.Avatars.Count > 0;
    public bool HasMemo => Info.Memo.Length > 0;

    /// <returns>読めない画像ならnull。</returns>
    public static Bitmap? LoadImage(string path) => LoadImage(() => File.OpenRead(path));

    /// <returns>読めない画像ならnull。</returns>
    public static Bitmap? LoadImage(byte[] image) => LoadImage(() => new MemoryStream(image));

    private static Bitmap? LoadImage(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            return Bitmap.DecodeToWidth(stream, 292); // 表示幅146の2倍
        }
        catch (Exception)
        {
            return null; // 画像の破損は種類ごとに例外が異なる。画像がなくても使えるため表示だけ諦める
        }
    }

    /// <summary>画像を幅600以下のWebPにする。</summary>
    /// <returns>読めない画像や、小さくならない画像は、受け取ったものをそのまま返す。</returns>
    public static byte[] ShrinkImage(byte[] image)
    {
        const int maxWidth = 600;
        using var data = SKData.CreateCopy(image);
        using var codec = SKCodec.Create(data);
        if (codec is null || (codec.EncodedFormat == SKEncodedImageFormat.Webp && codec.Info.Width <= maxWidth)) return image;

        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return image;
        var width = Math.Min(maxWidth, bitmap.Width);
        using var small = bitmap.Resize(new SKSizeI(width, Math.Max(1, (int)((long)bitmap.Height * width / bitmap.Width))), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var result = small?.Encode(SKEncodedImageFormat.Webp, 80);
        return result is not null && result.Size < image.Length ? result.ToArray() : image;
    }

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
    public string Detail => $"{FileSize.Format(File.Length)}　{Path.GetDirectoryName(File.RelativePath)}";

    /// <summary>インポートリストに入っているか。</summary>
    [ObservableProperty] private bool _isQueued;
}
