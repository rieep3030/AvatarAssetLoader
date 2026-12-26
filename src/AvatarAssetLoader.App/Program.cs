using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;

namespace AvatarAssetLoader;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // アンインストーラーから起動中か確認するための印。セットアップ時の自動終了には干渉しない。
        using var running = MarkRunning();
        if (!SingleInstance.TryStart(SingleInstance.ExistingPaths(args))) return;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        if (SingleInstance.RestartOnExit) SingleInstance.Restart();
    }

    private static Mutex? MarkRunning()
    {
        try { return OperatingSystem.IsWindows() ? new Mutex(false, @"Local\AvatarAssetLoader-Running") : null; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return null; } // 管理者として開いたものがあるなど。印は1つあれば足りる
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseWin32().UseSkia().UseHarfBuzz();
}

/// <summary>アプリを1つだけ動かす。2つ目を起動したら、取り込むファイルの場所を1つ目へ渡して終わる。</summary>
public static class SingleInstance
{
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(15);
    private static Mutex? _mutex; // 動いている間ずっと持つ。手放すと、2つ目が起動できてしまう

    // パイプの名前はPC全体で共通のため、同時にサインインしているほかの人と分ける
    private static string Name { get; } = $"AvatarAssetLoader-{Environment.UserName}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    public static string[] ExistingPaths(IEnumerable<string>? args) => (args ?? []).Where(Path.Exists).Select(Path.GetFullPath).ToArray();

    /// <summary>1つ目ならtrue。2つ目なら、1つ目へ渡してfalse。</summary>
    public static bool TryStart(string[] paths)
    {
        try
        {
            _mutex = new Mutex(false, $@"Local\{Name}");
            for (var start = Environment.TickCount64; Environment.TickCount64 - start < GiveUp.TotalMilliseconds;)
            {
                if (IsFirst(_mutex)) return true;
                if (Send(paths)) return false;
                // 1つ目が起動の途中か、終わるところ。どちらかに決まるまで繰り返す
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
        return true; // 渡せないときは、何も起きないより2つ目を開くほうがよい
    }

    /// <summary>閉じた後に開き直す。</summary>
    public static bool RestartOnExit { get; set; }

    /// <summary>新しく起動するほうを1つ目にする。画面を閉じ、データを使い終わった後に、TryStartと同じスレッドで呼ぶ。</summary>
    public static void Restart()
    {
        try
        {
            _mutex?.ReleaseMutex(); // 持ったままだと、新しいほうがこちらへ渡して終わってしまう
        }
        catch (ApplicationException) { } // 15秒待っても決まらず、持たずに開いていた
        try
        {
            using var process = System.Diagnostics.Process.Start(Environment.ProcessPath!);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { } // 利用者が開いたときに続きを行う
    }

    private static bool IsFirst(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; } // 前のアプリが途中で止まった
    }

    private static bool Send(string[] paths)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1000);
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1); // 1つ目がウィンドウを前に出せるようにする
            pipe.Write(JsonSerializer.SerializeToUtf8Bytes(paths));
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            return false;
        }
    }

    /// <summary>2つ目からの受け取りを始める。</summary>
    /// <param name="received">画面とは別のスレッドで呼ぶ。</param>
    public static void Listen(Action<string[]> received) => _ = Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (await JsonSerializer.DeserializeAsync<string[]>(pipe, cancellationToken: timeout.Token) is { } paths) received(paths);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException)
            {
                await Task.Delay(200); // 途中で切れた。次を待つ
            }
        }
    });

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
