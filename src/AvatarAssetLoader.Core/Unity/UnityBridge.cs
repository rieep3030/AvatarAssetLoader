using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AvatarAssetLoader.Core.Unity;

public enum BridgeState { NotInstalled, Outdated, Installed }

/// <summary>読み込みを依頼した結果。</summary>
public enum SendResult
{
    /// <summary>Unityがインポート画面を開いた。</summary>
    Opened,
    /// <summary>Unityは受け取ったが、ファイルが見つからなかった。</summary>
    FileNotFound,
    /// <summary>時間内に受け取られなかったため、依頼を取り消した。</summary>
    NoResponse,
    /// <summary>Unityは受け取ったが結果が返ってこない、または依頼を取り消せなかった。</summary>
    Unconfirmed,
}

/// <summary>
/// プロジェクトへ入れた連携スクリプトとのやり取り。
/// 依頼は「プロジェクト/Library/AvatarAssetLoaderBridge/request.json」に置き、スクリプト側が受け取ると消える。
/// 結果は、スクリプト側が同じ場所の「result.json」に書く。
/// </summary>
public sealed partial class UnityBridge(Func<int, bool>? isUnityProcess = null)
{
    public const string ScriptRelativePath = "Assets/AvatarAssetLoaderBridge/Editor/AvatarAssetLoaderBridge.cs";

    /// <summary>連携スクリプト内のVersionと揃える。やり取りの形を変えたら両方を上げる。</summary>
    public const int Version = 3;

    private static readonly string Script = LoadScript();
    private static readonly TimeSpan ResultTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(5);
    private readonly Func<int, bool> _isUnityProcess = isUnityProcess ?? IsUnityProcess;

    private const string Name = "AvatarAssetLoaderBridge";
    private const string OldName = "AssetLoaderBridge"; // v0.6.0-pre.4まで

    private static string ScriptPath(UnityProject p, string name = Name) => Path.Combine(p.FolderPath, "Assets", name, "Editor", name + ".cs");
    private static string ExchangeFolder(UnityProject p) => Path.Combine(p.FolderPath, "Library", Name);

    public BridgeState GetState(UnityProject project)
    {
        if (File.Exists(ScriptPath(project, OldName))) return BridgeState.Outdated;
        var path = ScriptPath(project);
        if (!File.Exists(path)) return BridgeState.NotInstalled;
        return WithoutCr(File.ReadAllText(path)) == WithoutCr(Script) ? BridgeState.Installed : BridgeState.Outdated;
    }

    // Gitの設定によっては、改行の形だけが変わる
    private static string WithoutCr(string text) => text.Replace("\r\n", "\n");

    /// <summary>スクリプトが読み込まれた状態で、そのプロジェクトがUnityで開かれているか。</summary>
    public bool IsConnected(UnityProject project) => FindProcessId(project) is not null;

    public void Install(UnityProject project)
    {
        CheckNoLinks(project);
        var path = ScriptPath(project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Script);
        Delete(ScriptPath(project, OldName));
        ForgetConnection(project);
    }

    /// <summary>このツールが追加したファイルだけを消す。利用者が置いた別のファイルは残す。</summary>
    public void Uninstall(UnityProject project)
    {
        CheckNoLinks(project);
        Delete(ScriptPath(project));
        Delete(ScriptPath(project, OldName));
        ForgetConnection(project);
    }

    // リンクをたどって書くと、プロジェクトの外のファイルを変えてしまう。Assetsそのもののリンクは、利用者が使っていることがあるため調べない
    private static void CheckNoLinks(UnityProject project)
    {
        foreach (var name in new[] { Name, OldName })
        {
            var script = ScriptPath(project, name);
            var editor = Path.GetDirectoryName(script)!;
            foreach (FileSystemInfo item in new FileSystemInfo[] { new DirectoryInfo(Path.GetDirectoryName(editor)!), new DirectoryInfo(editor), new FileInfo(script) })
                if (item.LinkTarget is not null) throw new IOException($"連携スクリプトの場所がリンクになっているため、変更しませんでした。{item.FullName}");
        }
    }

    private static void Delete(string script)
    {
        var editor = Path.GetDirectoryName(script)!;
        var root = Path.GetDirectoryName(editor)!;

        if (!Directory.Exists(editor)) return;
        File.Delete(script);
        File.Delete(script + ".meta");
        foreach (var folder in new[] { editor, root })
        {
            if (!Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(folder).Any()) break;
            Directory.Delete(folder);
            File.Delete(folder + ".meta");
        }
    }

    // 以前の接続の記録を消す。スクリプトが動いていれば、すぐに書き直される
    private static void ForgetConnection(UnityProject project)
    {
        var alive = Path.Combine(ExchangeFolder(project), "alive.json");
        if (File.Exists(alive)) File.Delete(alive);
    }

    /// <summary>追加したスクリプトがUnityに読み込まれるのを待つ。時間内に接続できなければfalse。</summary>
    public async Task<bool> WaitForConnectionAsync(UnityProject project, TimeSpan timeout, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        while (!IsConnected(project))
        {
            if (watch.Elapsed > timeout) return false;
            await Task.Delay(300, ct);
        }
        return true;
    }

    /// <summary>読み込みを依頼し、結果を待つ。時間内に受け取られなければ、依頼を取り消す。</summary>
    public async Task<SendResult> SendAsync(UnityProject project, string packagePath, TimeSpan timeout, CancellationToken ct = default)
    {
        if (FindProcessId(project) is not { } pid) return SendResult.NoResponse;

        var id = Guid.NewGuid().ToString("N");
        var request = Path.Combine(ExchangeFolder(project), "request.json");
        var working = request + ".tmp";
        File.Delete(working); // リンクが置かれていても、その先には書かない
        await File.WriteAllTextAsync(working, JsonSerializer.Serialize(new { id, packagePath, createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }), ct);
        File.Move(working, request, overwrite: true);
        BringToFront(pid);

        var watch = Stopwatch.StartNew();
        try
        {
            while (File.Exists(request))
            {
                if (watch.Elapsed > timeout && Withdraw()) return SendResult.NoResponse;
                // 使用中で取り消せなければ、しばらくはUnityが受け取るかもしれない。中止したとは言い切れない
                if (watch.Elapsed > timeout + GiveUp) return SendResult.Unconfirmed;
                await Task.Delay(200, ct);
            }

            // 受け取った直後に書かれるので、長くは待たない
            for (watch.Restart(); watch.Elapsed < ResultTimeout; await Task.Delay(100, ct))
                if (ReadResult(project, id) is { } found) return found ? SendResult.Opened : SendResult.FileNotFound;
            return SendResult.Unconfirmed;
        }
        catch (OperationCanceledException)
        {
            Withdraw();
            throw;
        }

        // 取り消せたらtrue。直前に受け取られていた場合は、移動先の名前へ変えられずfalse
        bool Withdraw()
        {
            try
            {
                File.Move(request, working, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private static bool? ReadResult(UnityProject project, string id)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(ExchangeFolder(project), "result.json")));
            return json.RootElement.GetProperty("id").GetString() == id ? json.RootElement.GetProperty("found").GetBoolean() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private int? FindProcessId(UnityProject project)
    {
        try
        {
            var path = Path.Combine(ExchangeFolder(project), "alive.json");
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var pid = json.RootElement.GetProperty("pid").GetInt32();
            var version = json.RootElement.TryGetProperty("version", out var v) ? v.GetInt32() : 1;
            return version == Version && _isUnityProcess(pid) && IsSameProject(project, path, json.RootElement.GetProperty("project").GetString()) ? pid : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    // 起動中のプロジェクトを複製すると、alive.jsonも一緒に複製される。
    // 場所の書き方は、リンクやドライブの割り当てで変わることがあるため、違うときは同じファイルかどうかを日時で見分ける
    private static bool IsSameProject(UnityProject project, string alive, string? opened)
    {
        if (string.IsNullOrEmpty(opened)) return false;
        var other = new UnityProject(Path.TrimEndingDirectorySeparator(Path.GetFullPath(opened)), "");
        if (other.IsSameFolder(project)) return true;
        var (a, b) = (new FileInfo(alive), new FileInfo(Path.Combine(ExchangeFolder(other), "alive.json")));
        return b.Exists && a.CreationTimeUtc == b.CreationTimeUtc && a.LastWriteTimeUtc == b.LastWriteTimeUtc;
    }

    private static bool IsUnityProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.Equals("Unity", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Unityを手前に出す。Unityは手前に来たときにスクリプトの追加を検知するため。失敗しても支障はない。</summary>
    public static void BringToFront(int pid)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            var window = process.MainWindowHandle;
            const int restore = 9;
            if (IsIconic(window)) ShowWindow(window, restore);
            SetForegroundWindow(window);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    private static string LoadScript()
    {
        using var stream = typeof(UnityBridge).Assembly.GetManifestResourceStream("AvatarAssetLoaderBridge.cs")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
