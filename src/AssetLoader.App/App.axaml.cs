using AssetLoader.Core.Library;
using AssetLoader.ViewModels;
using AssetLoader.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Microsoft.Data.Sqlite;

namespace AssetLoader;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetLoader");
            var window = new MainWindow();
            try
            {
                var main = new MainViewModel(window, dataFolder);
                window.DataContext = main;
                desktop.MainWindow = window;
                desktop.Exit += (_, _) => main.Dispose();
            }
            catch (Exception ex) when (ex is SqliteException or LibraryException or IOException or UnauthorizedAccessException)
            {
                desktop.MainWindow = StartupError(dataFolder, ex.Message);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    // データを壊さないよう、開けないときは何も書き換えずに知らせるだけにする
    private static Window StartupError(string dataFolder, string message) => new()
    {
        Title = "AssetLoader",
        Width = 560,
        SizeToContent = SizeToContent.Height,
        Content = new SelectableTextBlock
        {
            Margin = new Thickness(24),
            TextWrapping = TextWrapping.Wrap,
            Text = $"データを開けないため、起動できませんでした。\n\n{message}\n\nデータの場所: {dataFolder}",
        },
    };
}
