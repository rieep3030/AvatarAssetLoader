using AvatarAssetLoader.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace AvatarAssetLoader.Views;

/// <summary>左の欄の項目を縦に並べ、「すべて」、ピン止めしたもの、残りの間に横線を引く。</summary>
/// <remarks>線は項目ではなくパネルが持つ。並べ替えで項目をずらしている間も、線は動かない。</remarks>
public sealed class GroupPanel : StackPanel
{
    private const double Gap = 13; // 線の上下を合わせた間隔
    private const double Inset = 4;

    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<GroupPanel, IBrush?>(nameof(Line));

    /// <summary>区切りの最初の項目の上に空ける、線を引くための間隔。</summary>
    public static readonly IValueConverter TopMargin = new FuncValueConverter<bool, Thickness>(starts => new Thickness(0, starts ? Gap : 0, 0, 0));

    private readonly Border[] _lines = [new() { IsHitTestVisible = false }, new() { IsHitTestVisible = false }]; // 区切りは多くても3つ

    public GroupPanel()
    {
        // Childrenに入れると、項目として数えられてしまう
        VisualChildren.AddRange(_lines);
        foreach (var line in _lines) line.Bind(Border.BackgroundProperty, this.GetObservable(LineProperty));
    }

    public IBrush? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var line in _lines) line.Measure(Size.Infinity);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        var starts = Children.Where(c => c.DataContext is IGroupItem { StartsGroup: true }).ToList();
        for (var i = 0; i < _lines.Length; i++)
            _lines[i].Arrange(i < starts.Count ? new Rect(Inset, starts[i].Bounds.Top - (Gap + 1) / 2, Math.Max(0, finalSize.Width - Inset * 2), 1) : default);
        return size;
    }
}
