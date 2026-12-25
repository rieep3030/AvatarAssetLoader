using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace AvatarAssetLoader.Views;

/// <summary>
/// 同じ大きさの項目を左から並べて折り返す、一覧用のパネル。見えている行の前後だけ部品を作る。
/// 標準のWrapPanelは全件の部品を作るため、登録が多いと絞り込みのたびに画面が止まる。
/// </summary>
public sealed class UniformWrapPanel : VirtualizingPanel
{
    private const int SpareRows = 1; // 見えている範囲の前後に、余分に作っておく行

    private readonly Dictionary<int, Control> _shown = [];
    private readonly Stack<Control> _pool = new();
    private Rect _viewport;
    private Size _item; // 余白を含む、1件の大きさ
    private int _columns = 1;

    public UniformWrapPanel() => EffectiveViewportChanged += (_, e) =>
    {
        if (e.EffectiveViewport == _viewport) return;
        _viewport = e.EffectiveViewport;
        InvalidateMeasure();
    };

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Items.Count == 0)
        {
            HideAll();
            return default;
        }

        // 1件目で大きさを測る。どの項目も同じ大きさになるように作ってある
        var first = Show(0);
        first.Measure(Size.Infinity);
        _item = first.DesiredSize;
        if (_item.Width <= 0 || _item.Height <= 0) return default;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : _item.Width * Items.Count;
        _columns = Math.Max(1, (int)(width / _item.Width));

        var (start, end) = VisibleRange();
        // 選んでいる項目は、見えなくなっても残す。Tabで一覧に入ったときの行き先になるため
        foreach (var index in _shown.Keys.Where(i => (i < start || i >= end) && !_shown[i].IsKeyboardFocusWithin && _shown[i] is not ListBoxItem { IsSelected: true }).ToList()) Hide(index);
        for (var i = start; i < end; i++) Show(i).Measure(_item);
        return new Size(width, Math.Ceiling(Items.Count / (double)_columns) * _item.Height);
    }

    // 初めての配置では見えている範囲がまだ分からないため、1画面分くらいを仮に作る
    private (int Start, int End) VisibleRange()
    {
        var (top, bottom) = _viewport.Height > 0 ? (_viewport.Top, _viewport.Bottom) : (0, 800);
        var start = Math.Max(0, (int)(top / _item.Height) - SpareRows) * _columns;
        var end = Math.Max(0, (int)Math.Ceiling(bottom / _item.Height) + SpareRows) * _columns;
        return (Math.Min(start, Items.Count), Math.Min(end, Items.Count));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, container) in _shown) container.Arrange(Place(index));
        return finalSize;
    }

    private Rect Place(int index) => new(new Point(index % _columns * _item.Width, index / _columns * _item.Height), _item);

    private Control Show(int index)
    {
        if (_shown.TryGetValue(index, out var shown)) return shown;
        var generator = ItemContainerGenerator!;
        var item = Items[index];
        generator.NeedsContainer(item, index, out var key);
        var container = _pool.TryPop(out var used) ? used : generator.CreateContainer(item, index, key);
        generator.PrepareItemContainer(container, item, index);
        AddInternalChild(container);
        generator.ItemContainerPrepared(container, item, index);
        return _shown[index] = container;
    }

    private void Hide(int index)
    {
        if (!_shown.Remove(index, out var container)) return;
        ItemContainerGenerator!.ClearItemContainer(container);
        RemoveInternalChild(container);
        _pool.Push(container);
    }

    private void HideAll()
    {
        foreach (var index in _shown.Keys.ToList()) Hide(index);
    }

    // 番号がずれるため、いったんすべて外す。作り直すのは見えている分だけなので、すぐに終わる
    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        HideAll();
        InvalidateMeasure();
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        if (_item == default) UpdateLayout();
        this.BringIntoView(Place(index));
        UpdateLayout();
        return ContainerFromIndex(index);
    }

    protected override Control? ContainerFromIndex(int index) => _shown.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, shown) in _shown) if (shown == container) return index;
        return -1;
    }

    protected override IEnumerable<Control>? GetRealizedContainers() => _shown.Values;

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        if (Items.Count == 0) return null;
        var current = from is Control control ? IndexFromContainer(control) : -1;
        if (current < 0 && direction is not (NavigationDirection.First or NavigationDirection.Last)) return null;
        var page = Math.Max(1, (int)(_viewport.Height / Math.Max(1, _item.Height))) * _columns;
        var next = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Left or NavigationDirection.Previous => current - 1,
            NavigationDirection.Right or NavigationDirection.Next => current + 1,
            NavigationDirection.Up => current - _columns,
            NavigationDirection.Down => current + _columns,
            NavigationDirection.PageUp => Math.Max(current % _columns, current - page),
            NavigationDirection.PageDown => Math.Min(Items.Count - 1, current + page),
            _ => current,
        };
        // 最後の行に真下の項目がなくても、行が残っていれば最後の項目へ進む
        if (direction == NavigationDirection.Down && next >= Items.Count && current / _columns < (Items.Count - 1) / _columns) next = Items.Count - 1;
        if (wrap) next = (next + Items.Count) % Items.Count;
        return next < 0 || next >= Items.Count || next == current ? null : ScrollIntoView(next);
    }
}
