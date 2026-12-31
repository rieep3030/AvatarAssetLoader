using AvatarAssetLoader.Core.Library;
using AvatarAssetLoader.Core.Booth;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;

namespace AvatarAssetLoader.ViewModels;

/// <summary>左の欄で、横線で仕切って並べるもの。</summary>
public interface IGroupItem
{
    /// <summary>「すべて」、ピン止めしたもの、残りの区切りの、最初の項目か。上に横線を引く。</summary>
    bool StartsGroup { get; set; }
}

/// <summary>左の欄のいちばん上の階層に並べるもの。カテゴリと、ピン止めしたアセット。</summary>
public interface ITopNode : IGroupItem
{
    string Name { get; }
    bool IsExpanded { get; set; }
}

/// <summary>「すべて」の下に出す、ピン止めしたアセット。カテゴリの中の同じアセットとは別の行にする。</summary>
public sealed partial class PinnedAsset(AssetItem asset) : ObservableObject, ITopNode
{
    public AssetItem Asset { get; } = asset;
    public string Name => Asset.Info.Title;
    [ObservableProperty] private bool _startsGroup;
    public bool IsExpanded { get => false; set { } } // 中に並べるものがない
}

/// <summary>左の欄に出すカテゴリ。</summary>
/// <param name="assets">開いたときに下へ並べるアセット。「すべて」は重複するため空にする。</param>
public sealed partial class CategoryItem(string name, int count, bool isPinned = false, IReadOnlyList<AssetItem>? assets = null) : ObservableObject, ITopNode
{
    public string Name { get; } = name;
    public int Count { get; } = count;
    public bool IsPinned { get; } = isPinned;
    public IReadOnlyList<AssetItem> Assets { get; } = assets ?? [];

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _startsGroup; // 並べ替えで変わる

    /// <summary>並べ替えのためにつかんでいるか。</summary>
    [ObservableProperty] private bool _isDragging;
}

/// <summary>左の欄に出す対応アバター。</summary>
public sealed partial class AvatarItem(string name, bool isPinned = false) : ObservableObject, IGroupItem
{
    public string Name { get; } = name;
    public bool IsPinned { get; } = isPinned;

    [ObservableProperty] private bool _startsGroup; // 並べ替えで変わる
}

/// <summary>一覧と詳細に表示するアセット。</summary>
public sealed partial class AssetItem(Asset asset, int color) : ObservableObject
{
    private static readonly IBrush[] Tints = [.. new[] { "#4F7CAC", "#2F8F83", "#7A6BA8", "#A4574F", "#B5772E", "#5E6B73", "#3D7FA6", "#6B7F3A" }.Select(Brush.Parse)];

    public Asset Asset { get; } = asset;
    public AssetInfo Info => Asset.Info;
    public IBrush Thumbnail { get; } = Tints[Math.Max(0, color) % Tints.Length];

    public string? ImagePath { get; init; }

    public bool HasBooth => Info.BoothId is not null;
    public string BoothLabel => Info.BoothId is { } id ? $"BOOTH {id}" : "BOOTH情報なし";
    public string StorageLabel => Asset.Storage == StorageMode.Copy ? "管理フォルダに保存" : $"元の場所を参照: {Asset.ReferencePath}";
    public bool IsReference => Asset.Storage == StorageMode.Reference;
    public bool IsPinned => Asset.IsPinned;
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
            if (stream.Length > 10 * 1024 * 1024) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            using var bitmap = Decode(buffer.ToArray());
            using var preview = Resize(bitmap, 292); // 表示幅146の2倍
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, preview.GetPixels(), new PixelSize(preview.Width, preview.Height), new Vector(96, 96), preview.RowBytes);
        }
        catch (Exception)
        {
            return null; // 読めない場合はカテゴリの色を表示
        }
    }

    private const int MaxWidth = 600; // 保存する画像の幅

    private static SKBitmap Decode(byte[] bytes)
    {
        const string error = "画像の形式またはサイズに対応していません。";
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Gif))
            throw new BoothException(error);

        var (w, h) = (codec.Info.Width, codec.Info.Height);
        if (w <= 0 || h <= 0 || Math.Max(w, h) > 8192 || (long)w * h > 40_000_000 || Math.Max(w, h) > Math.Min(w, h) * 32)
            throw new BoothException(error);

        // 対応する形式では復号時点で縮小する。目標の幅より小さくならない、最も小さい倍率を選ぶ。アニメーションは先頭フレームだけを使う。
        var scaled = new SKSizeI(w, h);
        if (codec.EncodedFormat != SKEncodedImageFormat.Webp && w > MaxWidth)
            scaled = Enumerable.Range(1, 8).Select(n => codec.GetScaledDimensions(n / 8f)).First(s => s.Width >= MaxWidth);
        var bitmap = new SKBitmap(new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        throw new BoothException(error);
    }

    private static SKBitmap Resize(SKBitmap bitmap, int maxWidth)
    {
        var ratio = Math.Min(1, (double)maxWidth / bitmap.Width);
        var size = new SKSizeI(Math.Max(1, (int)(bitmap.Width * ratio)), Math.Max(1, (int)(bitmap.Height * ratio)));
        return bitmap.Resize(size, new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new BoothException("画像を縮小できませんでした。");
    }

    /// <summary>保存する形まで小さくしてあるか。先頭の情報だけを読むため、中身が壊れているかは分からない。</summary>
    public static bool IsShrunk(byte[] image)
    {
        using var data = SKData.CreateCopy(image);
        using var codec = SKCodec.Create(data);
        return codec is { EncodedFormat: SKEncodedImageFormat.Webp } && codec.Info.Width <= MaxWidth;
    }

    public static byte[] ShrinkImage(byte[] image, bool compress = true)
    {
        try { return PrepareImage(image, compress); }
        catch (Exception ex) when (ex is not (BoothException or OperationCanceledException))
        {
            throw new BoothException("画像を処理できませんでした。", ex);
        }
    }

    private static byte[] PrepareImage(byte[] image, bool compress)
    {
        using var bitmap = Decode(image);
        if (!compress || IsShrunk(image)) return image;
        using var small = Resize(bitmap, MaxWidth);
        using var result = small.Encode(SKEncodedImageFormat.Webp, 80);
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
