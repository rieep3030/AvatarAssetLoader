using AvatarAssetLoader.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AvatarAssetLoader.Views;

public partial class SettingsDialog : UserControl
{
    public SettingsDialog()
    {
        InitializeComponent();
        Pages.AddHandler(KeyDownEvent, OnPagesKeyDown, RoutingStrategies.Tunnel);
        LogPage.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !LogPage.IsVisible) return;
            (DataContext as SettingsViewModel)?.Log.RefreshCommand.Execute(null);
            ShowNewestLog();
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

    // 読み直した後に、いちばん新しい記録を見せる
    private void OnRefreshClick(object? sender, RoutedEventArgs e) => ShowNewestLog();

    private void ShowNewestLog() => Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(LogList.ItemCount - 1), DispatcherPriority.Background);
}
