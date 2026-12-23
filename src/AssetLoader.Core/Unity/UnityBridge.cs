using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AssetLoader.Core.Unity;

public enum BridgeState { NotInstalled, Outdated, Installed }

/// <summary>
/// プロジェクトへ入れた連携スクリプトとのやり取り。
/// 依頼は「プロジェクト/Library/AssetLoaderBridge/request.json」に置き、スクリプト側が受け取ると消える。
/// </summary>
public sealed partial class UnityBridge(Func<int, bool>? isUnityProcess = null)
{
    public const string ScriptRelativePath = "Assets/AssetLoaderBridge/Editor/AssetLoaderBridge.cs";

    private static readonly string Script = LoadScript();
    private readonly Func<int, bool> _isUnityProcess = isUnityProcess ?? IsUnityProcess;

    private static string ScriptPath(UnityProject p) => Path.Combine(p.FolderPath, "Assets", "AssetLoaderBridge", "Editor", "AssetLoaderBridge.cs");
    private static string ExchangeFolder(UnityProject p) => Path.Combine(p.FolderPath, "Library", "AssetLoaderBridge");

    public BridgeState GetState(UnityProject project)
    {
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
    }

    /// <summary>このツールが追加したファイルだけを消す。利用者が置いた別のファイルは残す。</summary>
    public void Uninstall(UnityProject project)
    {
        var script = ScriptPath(project);
        var editor = Path.GetDirectoryName(script)!;
        var root = Path.GetDirectoryName(editor)!;

        File.Delete(script);
        File.Delete(script + ".meta");
        foreach (var folder in new[] { editor, root })
        {
            if (!Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(folder).Any()) break;
            Directory.Delete(folder);
            File.Delete(folder + ".meta");
        }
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
            return _isUnityProcess(pid) ? pid : null;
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

    // 背面のUnityは更新が遅くなることがあるため、手前に出す。失敗しても依頼は届く
    private static void BringToFront(int pid)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            SetForegroundWindow(process.MainWindowHandle);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    private static string LoadScript()
    {
        using var stream = typeof(UnityBridge).Assembly.GetManifestResourceStream("AssetLoaderBridge.cs")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
