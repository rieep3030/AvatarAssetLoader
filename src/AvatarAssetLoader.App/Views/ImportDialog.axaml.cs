using AvatarAssetLoader.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AvatarAssetLoader.Views;

public partial class ImportDialog : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private int _ticks;

    public ImportDialog()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) =>
        {
            if (DataContext is not ImportViewModel { IsOpen: true, IsBusy: false } vm) return;
            if (++_ticks % 3 == 0) await vm.DetectAsync();
            else vm.RefreshConnection();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private async void OnDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is ImportViewModel { ReadyFile: { } path } && TopLevel.GetTopLevel(this) is MainWindow window)
            await window.DragFileOutAsync(e, path);
    }
}
