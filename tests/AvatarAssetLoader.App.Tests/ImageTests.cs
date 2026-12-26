using AvatarAssetLoader.ViewModels;
using SkiaSharp;

namespace AvatarAssetLoader.AppTests;

public class ImageTests : AppTest
{
    private static byte[] Make(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            using var paint = new SKPaint { Color = new SKColor((uint)random.Next() | 0xff000000) };
            canvas.DrawCircle(random.Next(width), random.Next(height), random.Next(40), paint);
        }
        using var data = bitmap.Encode(format, 80);
        return data.ToArray();
    }

    [Theory]
    [InlineData(1000, 1500, SKEncodedImageFormat.Png, 900)]
    [InlineData(1090, 1090, SKEncodedImageFormat.Jpeg, 600)]
    [InlineData(1500, 1000, SKEncodedImageFormat.Webp, 400)]
    public void 保存する画像は幅600に縮める(int width, int height, SKEncodedImageFormat format, int expected)
    {
        using var result = SKBitmap.Decode(AssetItem.ShrinkImage(Make(width, height, format)));
        Assert.Equal((600, expected), (result.Width, result.Height));
    }

    [Theory]
    [InlineData(600, 600)]
    [InlineData(600, 1200)]
    public void 保存済みの幅600の画像は縮め直さない(int width, int height)
    {
        var image = Make(width, height, SKEncodedImageFormat.Webp);
        Assert.Same(image, AssetItem.ShrinkImage(image));
        Assert.True(AssetItem.IsShrunk(image));
    }

    [Fact]
    public void 小さくする必要がある画像と読めない画像は_小さくしてあるとみなさない()
    {
        Assert.False(AssetItem.IsShrunk(Make(601, 400, SKEncodedImageFormat.Webp)));
        Assert.False(AssetItem.IsShrunk(Make(600, 600, SKEncodedImageFormat.Png)));
        Assert.False(AssetItem.IsShrunk([1, 2, 3]));
    }

    [Theory]
    [InlineData(255)]
    [InlineData(128)]
    public Task 一覧の画像は元の色のまま表示する(byte alpha) => OnUi(() =>
    {
        using var source = new SKBitmap(600, 400);
        source.Erase(new SKColor(200, 40, 10, alpha));
        using var data = source.Encode(SKEncodedImageFormat.Png, 100);

        using var image = AssetItem.LoadImage(data.ToArray());
        using var saved = new MemoryStream();
        image!.Save(saved, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        using var result = SKBitmap.Decode(saved.ToArray());

        var color = result.GetPixel(100, 100);
        Assert.Equal(alpha, color.Alpha);
        Assert.InRange(color.Red, 197, 203);
        Assert.InRange(color.Green, 37, 43);
        Assert.InRange(color.Blue, 7, 13);
        return Task.CompletedTask;
    });
}
