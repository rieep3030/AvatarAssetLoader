using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AvatarAssetLoader.Core.Unity;

public enum BridgeState { NotInstalled, Outdated, Installed }

/// <summary>
/// プロジェクトへ入れた連携スクリプトとのやり取り。
/// 依頼は「プロジェクト/Library/AvatarAssetLoaderBridge/request.json」に置き、スクリプト側が受け取ると消える。
/// </summary>
public sealed partial class UnityBridge(Func<int, bool>? isUnityProcess = null)
{
    public const string ScriptRelativePath = "Assets/AvatarAssetLoaderBridge/Editor/AvatarAssetLoaderBridge.cs";

    /// <summary>連携スクリプト内のVersionと揃える。やり取りの形を変えたら両方を上げる。</summary>
    public const int Version = 2;

    private static readonly string Script = LoadScript();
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
        return File.ReadAllText(path) == Script ? BridgeState.Installed : BridgeState.Outdated;
    }

    /// <summary>スクリプトが読み込まれた状態で、そのプロジェクトがUnityで開かれているか。</summary>
    public bool IsConnected(UnityProject project) => FindProcessId(project) is not null;

    public void Install(UnityProject project)
    {
        var path = ScriptPath(project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Script);
        Delete(ScriptPath(project, OldName));
        ForgetConnection(project);
    }

    /// <summary>このツールが追加したファイルだけを消す。利用者が置いた別のファイルは残す。</summary>
    public void Uninstall(UnityProject project)
    {
        Delete(ScriptPath(project));
        Delete(ScriptPath(project, OldName));
        ForgetConnection(project);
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

    /// <summary>読み込みを依頼し、Unityが受け取ればtrue。時間内に受け取らなければ依頼を取り消してfalse。</summary>
    public async Task<bool> SendAsync(UnityProject project, string packagePath, TimeSpan timeout, CancellationToken ct = default)
    {
        if (FindProcessId(project) is not { } pid) return false;

        var request = Path.Combine(ExchangeFolder(project), "request.json");
        var working = request + ".tmp";
        await File.WriteAllTextAsync(working, JsonSerializer.Serialize(new { packagePath }), ct);
        File.Move(working, request, overwrite: true);
        BringToFront(pid);

        var watch = Stopwatch.StartNew();
        try
        {
            while (File.Exists(request))
            {
                if (watch.Elapsed > timeout) return !Withdraw();
                await Task.Delay(200, ct);
            }
            return true;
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
                File.Delete(working);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
        }
    }

    private int? FindProcessId(UnityProject project)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(ExchangeFolder(project), "alive.json")));
            var pid = json.RootElement.GetProperty("pid").GetInt32();
            var version = json.RootElement.TryGetProperty("version", out var v) ? v.GetInt32() : 1;
            return version == Version && _isUnityProcess(pid) ? pid : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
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
