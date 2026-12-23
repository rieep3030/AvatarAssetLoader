using AssetLoader.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AssetLoader.Views;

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
        if (DataContext is not ImportViewModel { ReadyFile: { } path } || TopLevel.GetTopLevel(this) is not { } top) return;

        // ドラッグ開始は押下イベントの中で行う必要があるため、同期で完了する読み取りだけを挟む
        if (await top.StorageProvider.TryGetFileFromPathAsync(path) is not { } file) return;
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy);
    }
}
