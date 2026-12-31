using System.Globalization;
using AvatarAssetLoader.ViewModels;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.Views;

/// <summary>カテゴリと、ピン止めしたアセットと対応アバターを長押しでつかみ、上下に動かして並べ替える。マウスだけが対象（タッチの長押しはメニューが開くため）。</summary>
/// <remarks>動かしている間は見た目の位置だけをずらし、放したときに一度だけ順番を変える。途中で項目の部品が作り直されず、滑らかに動く。</remarks>
public sealed class CategoryDrag
{
    private const double Slack = 6; // 長押し中の手ぶれとして許す距離
    private const double Edge = 16; // 一覧の端からこの距離に入ると、一覧を送る

    private readonly ItemsControl _list;
    private readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _scroll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private IGroupItem? _item;
    private IPointer? _pointer;
    private Point _position;
    private Point _start;
    private double _grab; // つかんだ項目の上端から、つかんだ位置までの距離
    private int _target;
    private bool _onArrow; // 開閉の矢印を押して始めた
    private bool _moved; // 手ぶれとして許す距離より動かした

    public CategoryDrag(ItemsControl list)
    {
        _list = list;
        _hold.Tick += (_, _) => Begin();
        _scroll.Tick += (_, _) => ScrollAtEdge();
        list.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        list.PointerCaptureLost += (_, _) => { if (IsDragging && _pointer?.Captured != _list) End(commit: false); };
    }

    public bool IsDragging { get; private set; }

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
        if (IsDragging) { Cancel(); return; } // 放した知らせが届かないまま、また押された
        Reset();
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c is TreeViewItem or ListBoxItem);
        if (row?.DataContext is not IGroupItem node || !MainViewModel.CanMove(node)) return;
        _item = node;
        _pointer = e.Pointer;
        _start = _position = e.GetPosition(_list);
        _onArrow = (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null;
        _moved = false;
        _hold.Start();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_item is null) return;
        // 左を押したまま別のボタンを押すと、押した知らせ（PointerPressed）ではなく、動いた知らせとしてここに届く
        var buttons = e.GetCurrentPoint(_list).Properties;
        if (buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed || buttons.IsXButton1Pressed || buttons.IsXButton2Pressed)
        {
            if (!Cancel()) Reset();
            return;
        }
        _position = e.GetPosition(_list);
        _moved |= Point.Distance(_position, _start) > Slack;
        if (IsDragging) MoveToPointer();
        else if (_moved) Reset();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!IsDragging) { Reset(); return; }
        // つかむとボタンのクリックにならないため、動かさずに放した矢印は、ここで開閉する
        var arrow = _onArrow && !_moved ? _item as ITopNode : null;
        End(commit: _moved);
        if (arrow is not null) arrow.IsExpanded = !arrow.IsExpanded;
    }

    private void Begin()
    {
        _hold.Stop();
        if (_item is null || _list.ContainerFromItem(_item) is not { } container) { Reset(); return; }
        foreach (var c in _list.GetRealizedContainers())
        {
            Place(c, 0, animate: false);
            c.ZIndex = 0;
        }
        container.ZIndex = 1;
        container.Classes.Add("dragging");
        _target = _list.Items.IndexOf(_item);
        _grab = PointerY() - container.Bounds.Y;
        IsDragging = true;
        if (_item is CategoryItem category) category.IsDragging = true;
        _pointer?.Capture(_list);
        _scroll.Start();
    }

    /// <summary>一覧の中身を基準にした、マウスの縦の位置。</summary>
    private double PointerY() => _list.TranslatePoint(_position, _list.ItemsPanelRoot!)?.Y ?? 0;

    /// <summary>つかんだ項目をマウスに付け、半分以上重なった項目に場所を空けさせる。</summary>
    private void MoveToPointer()
    {
        if (_item is null || Main is not { } main) return;
        var from = _list.Items.IndexOf(_item);
        if (from < 0 || _list.ContainerFromIndex(from) is not { } dragged) { End(commit: false); return; } // 一覧が作り直された

        var (first, last) = main.GetMoveRange(_item);
        var height = dragged.Bounds.Height;
        var top = Math.Clamp(PointerY() - _grab, _list.ContainerFromIndex(first)!.Bounds.Top, _list.ContainerFromIndex(last)!.Bounds.Bottom - height);
        Place(dragged, top - dragged.Bounds.Y, animate: false);

        _target = from;
        for (var i = first; i <= last; i++)
        {
            if (i == from) continue;
            var other = _list.ContainerFromIndex(i)!;
            var middle = other.Bounds.Center.Y;
            var shift = i > from && top + height > middle ? -1 : i < from && top < middle ? 1 : 0;
            _target -= shift;
            Place(other, shift * height, animate: true);
        }
    }

    private void ScrollAtEdge()
    {
        if (!_moved) return; // 長めのクリックだけで一覧が動き、順番が変わらないようにする
        if (_list.FindDescendantOfType<ScrollViewer>() is not { } viewer) return;
        var step = _position.Y < Edge ? -8 : _position.Y > _list.Bounds.Height - Edge ? 8 : 0;
        if (step == 0) return;
        viewer.Offset = viewer.Offset.WithY(Math.Clamp(viewer.Offset.Y + step, 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height)));
        _list.UpdateLayout();
        MoveToPointer();
    }

    private void End(bool commit)
    {
        var (item, pointer, target) = (_item, _pointer, _target);
        if (item is CategoryItem category) category.IsDragging = false;
        Reset();
        pointer?.Capture(null);
        if (item is null || Main is not { } main || !_list.Items.Contains(item)) return;

        // 今見えている位置を覚え、順番を変えた後に、そこから本来の位置へ滑らせる
        var before = new Dictionary<object, double>();
        foreach (var c in _list.GetRealizedContainers())
        {
            if (c.DataContext is { } key && c.TranslatePoint(default, _list) is { } top) before[key] = top.Y;
            c.Classes.Remove("dragging");
            Place(c, 0, animate: false);
        }
        if (commit && target != _list.Items.IndexOf(item))
        {
            main.MoveNode(item, target);
            main.SaveOrder(item);
        }
        _list.UpdateLayout();
        foreach (var c in _list.GetRealizedContainers())
        {
            c.ZIndex = c.DataContext == item ? 1 : 0;
            if (c.DataContext is not { } key || !before.TryGetValue(key, out var old) || c.TranslatePoint(default, _list) is not { } top || Math.Abs(old - top.Y) < 0.5) continue;
            Place(c, old - top.Y, animate: false);
            Place(c, 0, animate: true);
        }
    }

    /// <summary>項目の見た目の位置を、本来の位置から縦にずらす。</summary>
    private static void Place(Control container, double offset, bool animate)
    {
        if (!animate) container.Transitions = null;
        else container.Transitions ??= [new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut() }];
        var transform = string.Create(CultureInfo.InvariantCulture, $"translateY({offset:0.##}px)");
        // 同じ値を入れ直すと、動きが最初からやり直しになる
        if (container.Tag as string == transform && animate) return;
        container.Tag = transform;
        container.RenderTransform = TransformOperations.Parse(transform);
    }

    private void Reset()
    {
        _hold.Stop();
        _scroll.Stop();
        _item = null;
        IsDragging = false;
        _pointer = null;
    }
}
