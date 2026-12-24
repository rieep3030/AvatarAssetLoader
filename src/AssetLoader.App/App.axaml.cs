using System.Reflection;
using AssetLoader.Core;
using AssetLoader.Core.Library;
using AssetLoader.ViewModels;
using AssetLoader.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace AssetLoader;

public class App : Application
{
    /// <summary>リリース時に付けた番号。後ろに付くコミットの番号は除く。</summary>
    public static string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "不明";

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetLoader");
            var log = new AppLog(dataFolder);
            LogUnhandled(log);
            log.Info($"App started. version={Version} os=\"{Environment.OSVersion}\"");
            var window = new MainWindow();
            try
            {
                var main = new MainViewModel(window, dataFolder, log);
                window.DataContext = main;
                desktop.MainWindow = window;
                desktop.Exit += (_, _) => main.Dispose();
            }
            catch (Exception ex) when (ex is SqliteException or LibraryException or IOException or UnauthorizedAccessException)
            {
                log.Fatal("Startup failed.", ex);
                desktop.MainWindow = StartupError(dataFolder, ex.Message);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    // 記録だけを行い、終了するかどうかの動作は変えない
    private static void LogUnhandled(AppLog log)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) log.Fatal("Unhandled exception.", ex); };
        TaskScheduler.UnobservedTaskException += (_, e) => log.Error("Unobserved task exception.", e.Exception); // アプリは止まらない
        Dispatcher.UIThread.UnhandledException += (_, e) => log.Fatal("Unhandled exception.", e.Exception);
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
