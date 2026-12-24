using AssetLoader.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AssetLoader.Views;

public partial class SettingsDialog : UserControl
{
    public SettingsDialog()
    {
        InitializeComponent();
        Pages.AddHandler(KeyDownEvent, OnPagesKeyDown, RoutingStrategies.Tunnel);
        // 開いたときに、いちばん新しい記録を見せる
        LogPage.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && LogPage.IsVisible) Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(LogList.ItemCount - 1), DispatcherPriority.Background);
        };
    }

    /// <summary>左の欄を上下のキーで切り替える。項目を上と下に分けて並べると、一覧の標準の動作では動かないため。</summary>
    private void OnPagesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down)) return;
        Pages.SelectedIndex = Math.Clamp(Pages.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Pages.ItemCount - 1);
        Pages.ContainerFromIndex(Pages.SelectedIndex)?.Focus(NavigationMethod.Directional);
        e.Handled = true;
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
