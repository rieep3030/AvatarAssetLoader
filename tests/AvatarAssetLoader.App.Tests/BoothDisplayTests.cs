using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using AvatarAssetLoader.ViewModels;
using SkiaSharp;

namespace AvatarAssetLoader.AppTests;

public class BoothDisplayTests : AppTest
{
    [Fact]
    public Task 日付候補では自動送信せずブラウザ検索を選べる() => OnUi(() =>
    {
        using var library = new AssetLibrary(DataFolder);
        using var booth = new BoothClient(Root, new NoNetwork());
        var editor = new EditorViewModel(library, booth, Path.Combine(Root, "booth.json"), Shell, Log, null, (_, _) => { });
        editor.SetSource(Path.Combine(Root, "服_240229.zip"));
        Assert.True(editor.CanSearchInBrowser);
        Assert.Equal([240229], editor.IdCandidates);
        Assert.Empty(editor.BoothId);
        return Task.CompletedTask;
    });

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => throw new InvalidOperationException("Unexpected request");
    }

    [Fact]
    public Task 縦長の画像も高さの範囲に収める() => OnUi(() =>
    {
        using var bitmap = new SKBitmap(800, 1200);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var preview = AssetItem.LoadImage(data.ToArray());
        Assert.NotNull(preview);
        Assert.Equal(292, preview.PixelSize.Height);
        Assert.InRange(preview.PixelSize.Width, 1, 292);
        Assert.Throws<BoothException>(() => AssetItem.ShrinkImage([1, 2, 3], false));
        return Task.CompletedTask;
    });
}
