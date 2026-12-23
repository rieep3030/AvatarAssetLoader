using AssetLoader.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AssetLoader.Views;

/// <summary>カテゴリを長押しでつかみ、上下に動かして並べ替える。マウスだけが対象（タッチの長押しはメニューが開くため）。</summary>
public sealed class CategoryDrag
{
    private const double Slack = 6; // 長押し中の手ぶれとして許す距離
    private const double Edge = 16; // 一覧の端からこの距離に入ると、一覧を送る

    private readonly ListBox _list;
    private readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _scroll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private CategoryItem? _item;
    private IPointer? _pointer;
    private Point _position;
    private Point _start;

    public CategoryDrag(ListBox list)
    {
        _list = list;
        _hold.Tick += (_, _) => Begin();
        _scroll.Tick += (_, _) => ScrollAtEdge();
        list.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        list.PointerCaptureLost += (_, _) => { if (IsDragging && _pointer?.Captured != _list) End(commit: false); };
    }

    public bool IsDragging => _item?.IsDragging == true;

    private MainViewModel? Main => _list.DataContext as MainViewModel;

    /// <summary>つかむ前の順番に戻す。</summary>
    public bool Cancel()
    {
        if (!IsDragging) return false;
        End(commit: false);
        return true;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsDragging) { Cancel(); return; } // つかんだまま別のボタンを押した
        Reset();
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not CategoryItem item || !MainViewModel.CanPin(item)) return;
        _item = item;
        _pointer = e.Pointer;
        _start = _position = e.GetPosition(_list);
        _hold.Start();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_item is null) return;
        _position = e.GetPosition(_list);
        if (IsDragging) MoveToPointer();
        else if (Point.Distance(_position, _start) > Slack) Reset();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (IsDragging) End(commit: true);
        else Reset();
    }

    private void Begin()
    {
        _hold.Stop();
        if (_item is null || Main is not { } main || !main.Categories.Contains(_item)) { Reset(); return; }
        _item.IsDragging = true;
        _pointer?.Capture(_list); // 動かすと項目の部品は作り直されるため、一覧で受け取る
        _scroll.Start();
    }

    private void MoveToPointer()
    {
        if (_item is null || Main is not { } main) return;
        _list.UpdateLayout();
        foreach (var container in _list.GetRealizedContainers())
        {
            if (container.TranslatePoint(default, _list) is not { } top || _position.Y < top.Y || _position.Y >= top.Y + container.Bounds.Height) continue;
            main.MoveCategory(_item, _list.IndexFromContainer(container));
            return;
        }
    }

    private void ScrollAtEdge()
    {
        if (_list.FindDescendantOfType<ScrollViewer>() is not { } viewer) return;
        var step = _position.Y < Edge ? -8 : _position.Y > _list.Bounds.Height - Edge ? 8 : 0;
        if (step == 0) return;
        viewer.Offset = viewer.Offset.WithY(Math.Clamp(viewer.Offset.Y + step, 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height)));
        // 一覧の外まで動かしても、端に見えている項目の位置へ入れる
        _position = _position.WithY(Math.Clamp(_position.Y, 1, Math.Max(1, _list.Bounds.Height - 1)));
        MoveToPointer();
    }

    private void End(bool commit)
    {
        var pointer = _pointer;
        if (_item is not null) _item.IsDragging = false;
        Reset();
        pointer?.Capture(null);
        Main?.FinishMove(commit);
    }

    private void Reset()
    {
        _hold.Stop();
        _scroll.Stop();
        _item = null;
        _pointer = null;
    }
}
