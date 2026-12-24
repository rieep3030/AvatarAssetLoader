using AssetLoader.ViewModels;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AssetLoader.Views;

public partial class SettingsDialog : UserControl
{
    public SettingsDialog()
    {
        InitializeComponent();
        // 開いたときに、いちばん新しい記録を見せる
        LogPage.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && LogPage.IsVisible) Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(LogList.ItemCount - 1), DispatcherPriority.Background);
        };
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        vm.Log.Error = "";
        try
        {
            await clipboard.SetTextAsync(string.Join(Environment.NewLine, vm.Log.Entries));
        }
        catch (Exception ex)
        {
            vm.Log.Error = $"コピーできませんでした。{ex.Message}"; // ほかのアプリが使用中のときなど。例外の種類はOSによって異なる
        }
    }
}
