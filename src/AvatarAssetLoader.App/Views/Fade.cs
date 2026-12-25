using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.Views;

/// <summary>重ねて出す画面を、フェードで表示・非表示にする枠。ItemかIsOpenのどちらかを使う。</summary>
public sealed class Fade : Border
{
    public static readonly StyledProperty<object?> ItemProperty = AvaloniaProperty.Register<Fade, object?>(nameof(Item));
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<Fade, bool>(nameof(IsOpen));
    public static readonly DirectProperty<Fade, bool> IsCoveringProperty = AvaloniaProperty.RegisterDirect<Fade, bool>(nameof(IsCovering), f => f.IsCovering);

    internal static readonly TimeSpan Time = TimeSpan.FromMilliseconds(250);

    private readonly DispatcherTimer _end = new() { Interval = Time };
    private bool _shown;

    public Fade()
    {
        (IsVisible, Opacity) = (false, 0);
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = Time, Easing = new CubicEaseOut() }];
        _end.Tick += (_, _) => End();
    }

    /// <summary>中に出すもの。nullか空の文字列で閉じ、消え終わるまでは前の中身を見せる。</summary>
    public object? Item { get => GetValue(ItemProperty); set => SetValue(ItemProperty, value); }

    public bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

    /// <summary>画面の外側を押したときに、画面を一瞬縮めるか。</summary>
    public bool ShrinksOnOutsidePress { get; set; }

    /// <summary>表示し終わり、後ろを隠してもよい状態。</summary>
    public bool IsCovering { get; private set => SetAndRaise(IsCoveringProperty, ref field, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemProperty)
        {
            var hasItem = Item is not (null or "");
            if (hasItem && Child is not null) Child.DataContext = Item;
            Show(hasItem);
        }
        else if (change.Property == IsOpenProperty) Show(IsOpen);
    }

    /// <summary>先にこの画面を終える必要があることを伝える。入力中の内容が消えるため、閉じはしない。</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!ShrinksOnOutsidePress || e.Source != this) return;
        if (this.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("dialog") && b.IsEffectivelyVisible) is not { } dialog) return;
        dialog.Transitions ??= [new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(100) }];
        dialog.RenderTransform = TransformOperations.Parse("scale(0.97)");
        DispatcherTimer.RunOnce(() => dialog.RenderTransform = TransformOperations.Parse("scale(1)"), TimeSpan.FromMilliseconds(100));
    }

    private void Show(bool show)
    {
        if (show == _shown) return;
        _shown = show;
        _end.Stop();
        IsCovering = false;
        IsHitTestVisible = show;
        if (show)
        {
            IsVisible = true;
            // 初めて出すときは配置に時間がかかり、その間にフェードが終わってしまう。配置が済んでから始める
            Dispatcher.UIThread.Post(() => { if (_shown) Start(1); }, DispatcherPriority.Background);
            return;
        }
        // 消えかけの画面のボタンを、キーでもう一度押せないようにする
        if (IsKeyboardFocusWithin) TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        Start(0);
    }

    private void Start(double opacity)
    {
        Opacity = opacity;
        _end.Stop();
        _end.Start();
    }

    private void End()
    {
        _end.Stop();
        IsCovering = _shown;
        if (_shown) return;
        IsVisible = false;
        if (IsSet(ItemProperty) && Child is not null) Child.DataContext = null;
    }
}
