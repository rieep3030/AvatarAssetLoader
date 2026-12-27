using System.Reflection;
using System.Runtime.InteropServices;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Library;
using AvatarAssetLoader.ViewModels;
using AvatarAssetLoader.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader;

public class App : Application
{
    /// <summary>リリース時に付けた番号。後ろに付くコミットの番号は除く。</summary>
    public static string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "不明";

    public override void Initialize()
    {
        AddFont();
        AvaloniaXamlLoader.Load(this);
    }

    // App.axamlの「fonts:app」で使う。ファイルがなければ、Windowsのフォントで表示する
    private static void AddFont()
    {
        static Uri Font(string name) => new(Path.Combine(AppContext.BaseDirectory, name));
        var fonts = new EmbeddedFontCollection(new Uri("fonts:app"), Font("NotoSansJP-Regular.otf"));
        fonts.TryAddFontSource(Font("NotoSansJP-Bold.otf"));
        FontManager.Current.AddFontCollection(fonts);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            SingleInstance.Listen(paths => Dispatcher.UIThread.Post(() => Receive(desktop.MainWindow, paths)));
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dataFolder = Path.Combine(local, "AvatarAssetLoader");
            var oldFolder = Path.Combine(local, "AssetLoader"); // v0.6.0-pre.4まで
            var moved = false;
            try
            {
                // ログも新しい場所に作るため、記録を始める前に移す
                moved = AssetLibrary.MoveOldData(oldFolder, dataFolder);
            }
            catch (LibraryException ex)
            {
                // 新しい場所を作ると次に移せなくなるため、元の場所に記録する
                new AppLog(oldFolder).Fatal("Failed to move the data folder.", ex);
                desktop.MainWindow = StartupError(oldFolder, ex.Message);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            bool reset;
            try
            {
                reset = LibraryReset.Finish(dataFolder); // ログも消すため、記録を始める前に行う
            }
            catch (LibraryException ex)
            {
                new AppLog(dataFolder).Fatal("Failed to finish the reset.", ex);
                desktop.MainWindow = StartupError(dataFolder, ex.Message);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            var log = new AppLog(dataFolder);
            LogUnhandled(log);
            log.Info($"App started. version={Version} os=\"{Environment.OSVersion}\"");
            if (reset) log.Info("App data was reset.");
            if (moved) log.Info($"Data folder moved. from=\"{oldFolder}\" to=\"{dataFolder}\"");
            var window = new MainWindow();
            try
            {
                var main = new MainViewModel(window, dataFolder, log);
                window.DataContext = main;
                window.KeepPlacement(Path.Combine(dataFolder, "window.json"), log);
                desktop.MainWindow = window;
                desktop.Exit += (_, _) => main.Dispose();
                window.Opened += (_, _) =>
                {
                    var paths = SingleInstance.ExistingPaths(desktop.Args);
                    if (paths.Length > 0) main.Receive(paths);
                    if (reset) main.Status = "リセットしました！";
                    _ = main.StartUpdateAsync();
                };
            }
            catch (Exception ex) when (ex is SqliteException or LibraryException or IOException or UnauthorizedAccessException)
            {
                log.Fatal("Startup failed.", ex);
                desktop.MainWindow = StartupError(dataFolder, ex.Message);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    // 開いている画面で受け取り、前に出す
    private static void Receive(Window? window, string[] paths)
    {
        if (window is null) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = (window as MainWindow)?.LastState ?? WindowState.Normal;
        window.Activate();
        if (paths.Length > 0) (window.DataContext as MainViewModel)?.Receive(paths);
    }

    // 記録して知らせるだけで、終了するかどうかの動作は変えない
    private static void LogUnhandled(AppLog log)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) log.Fatal("Unhandled exception.", ex);
            CrashMessage.Show(log.Folder);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => log.Error("Unobserved task exception.", e.Exception); // アプリは止まらない
        Dispatcher.UIThread.UnhandledException += (_, e) => log.Fatal("Unhandled exception.", e.Exception);
    }

    /// <summary>突然閉じた理由と、ログの場所を知らせる。アプリの画面はもう使えないかもしれないため、Windowsのものを使う。</summary>
    private static class CrashMessage
    {
        private static int _shown;

        public static void Show(string logFolder)
        {
            if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref _shown, 1) != 0) return;
            const uint errorIcon = 0x10, foreground = 0x10000;
            _ = MessageBoxW(0, $"問題が発生したため、AvatarAssetLoaderを終了します。\n\nエラーログの保存先: {logFolder}", "AvatarAssetLoader", errorIcon | foreground);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
    }

    // データを壊さないよう、開けないときは何も書き換えずに知らせるだけにする
    private static Window StartupError(string dataFolder, string message) => new()
    {
        Title = "AvatarAssetLoader",
        Width = 560,
        SizeToContent = SizeToContent.Height,
        Content = new SelectableTextBlock
        {
            Margin = new Thickness(24),
            TextWrapping = TextWrapping.Wrap,
            Text = $"データを開けなかったため、アプリを起動できませんでした。\n\n{message}\n\nデータの保存先: {dataFolder}",
        },
    };
}
