using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.ViewModels;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // 画面のスレッドは1つだけ

namespace AvatarAssetLoader.AppTests;

/// <summary>画面を出さずに、実物のアプリの部品を動かすテストの土台。1件ごとに空のデータの場所を使う。</summary>
public abstract class AppTest : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(AppTest));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    protected string Root { get; } = Directory.CreateTempSubdirectory("assetloader-app-test-").FullName;
    protected string DataFolder => Path.Combine(Root, "data");
    protected AppLog Log => field ??= new AppLog(DataFolder);
    protected FakeShell Shell { get; } = new();

    /// <summary>画面のスレッドで実行する。アプリでは終了につながる、捕まえていない例外も失敗にする。</summary>
    protected static async Task OnUi(Func<Task> test)
    {
        Exception? unhandled = null;
        await Session.Dispatch(async () =>
        {
            void Catch(object _, DispatcherUnhandledExceptionEventArgs e) { unhandled ??= e.Exception; e.Handled = true; }
            Dispatcher.UIThread.UnhandledException += Catch;
            try { await test(); }
            finally { Dispatcher.UIThread.UnhandledException -= Catch; }
            return 0;
        }, CancellationToken.None);
        Assert.Null(unhandled);
    }

    protected static async Task WaitUntil(Func<bool> condition, int seconds = 10)
    {
        for (var start = Environment.TickCount64; !condition(); await Task.Delay(10))
            Assert.True(Environment.TickCount64 - start < seconds * 1000, "時間内に終わらなかった");
    }

    protected string MakePackage(string path, params (int Guid, string Path, string Content)[] assets)
    {
        var file = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var tar = new TarWriter(new GZipStream(File.Create(file), CompressionLevel.Fastest), TarEntryFormat.Gnu);
        foreach (var (guid, assetPath, content) in assets)
            foreach (var (part, text) in new[] { ("asset", content), ("asset.meta", "meta"), ("pathname", assetPath) })
                tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, $"{guid:x32}/{part}") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        return file;
    }

    public virtual void Dispose()
    {
        try { Directory.Delete(Root, true); }
        catch (IOException) { } // 使い終わるのが遅れたファイルは、OSの一時フォルダの掃除に任せる
        GC.SuppressFinalize(this);
    }
}

/// <summary>OSのダイアログなどの代わり。返す値を先に入れておき、渡されたものを記録する。</summary>
public sealed class FakeShell : IShell
{
    public IReadOnlyList<string> Packages { get; set; } = [];
    public string? AssetFile { get; set; }
    public string? Folder { get; set; }
    public List<string> Launched { get; } = [];
    public List<Uri> Opened { get; } = [];
    public bool Exited { get; private set; }

    public Task<IReadOnlyList<string>> PickPackagesAsync() => Task.FromResult(Packages);
    public Task<string?> PickAssetFileAsync() => Task.FromResult(AssetFile);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult(Folder);
    public Task<bool> LaunchFileAsync(string path) { Launched.Add(path); return Task.FromResult(true); }
    public Task<bool> OpenFolderAsync(string path) { Launched.Add(path); return Task.FromResult(true); }
    public Task<bool> OpenUrlAsync(Uri url) { Opened.Add(url); return Task.FromResult(true); }
    public Action? OnExit { get; set; }
    public bool Restarted { get; private set; }
    public void Restart() => Restarted = true;
    public void Exit() { Exited = true; OnExit?.Invoke(); }
}
