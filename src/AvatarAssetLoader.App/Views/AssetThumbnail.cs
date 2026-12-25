using Avalonia;
using Avalonia.Controls;
using AvatarAssetLoader.ViewModels;

namespace AvatarAssetLoader.Views;

/// <summary>一覧の表示範囲内だけ画像を保持する。スクロール時の同時復号数も制限する。</summary>
public sealed class AssetThumbnail : Image
{
    private static readonly SemaphoreSlim Slots = new(2);
    private bool _visible;
    private int _generation;

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    public AssetThumbnail()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            var visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (visible == _visible) return;
            _visible = visible;
            Refresh();
        };
        DataContextChanged += (_, _) => Refresh();
        DetachedFromVisualTree += (_, _) => { _visible = false; Refresh(); };
    }

    private async void Refresh()
    {
        var current = ++_generation;
        var previous = Source as IDisposable;
        Source = null;
        previous?.Dispose();
        if (!_visible || DataContext is not AssetItem { ImagePath: { } path }) return;

        await Slots.WaitAsync();
        try
        {
            if (current != _generation) return;
            var bitmap = await Task.Run(() => AssetItem.LoadImage(path));
            if (current == _generation) Source = bitmap;
            else bitmap?.Dispose();
        }
        finally { Slots.Release(); }
    }
}
