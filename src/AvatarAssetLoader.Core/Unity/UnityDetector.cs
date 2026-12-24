using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core.Unity;

/// <summary>起動中のUnityと、そこで開かれているプロジェクト。</summary>
public sealed record RunningUnity(int ProcessId, UnityProject Project);

/// <summary>
/// 起動中のUnityの起動引数から、開いているプロジェクトを調べる。
/// 引数にはUnity Hubの認証情報が含まれることがあるため、プロジェクトの場所以外は保持も記録もしない。
/// </summary>
public sealed partial class UnityDetector(Func<IEnumerable<(int ProcessId, string CommandLine)>>? source = null)
{
    private readonly Func<IEnumerable<(int ProcessId, string CommandLine)>> _source = source ?? ReadUnityProcesses;

    public IReadOnlyList<RunningUnity> Find()
    {
        var found = new List<RunningUnity>();
        foreach (var (pid, commandLine) in _source())
        {
            if (ParseProjectPath(commandLine) is { } path && UnityProject.TryOpen(path) is { } project
                && !found.Any(f => f.Project.IsSameFolder(project)))
                found.Add(new RunningUnity(pid, project));
        }
        return found;
    }

    /// <summary>画面を持たない処理用のUnity（バッチ実行・インポート専用プロセス）はnullにする。</summary>
    public static string? ParseProjectPath(string commandLine)
    {
        if (BackgroundRegex().IsMatch(commandLine)) return null;
        var match = ProjectPathRegex().Match(commandLine);
        return match.Success ? match.Groups["path"].Value : null;
    }

    [GeneratedRegex("""(?<=^|\s)"?-(?:projectPath|createProject)"?[\s=]+(?:"(?<path>[^"]+)"|(?<path>[^\s"]+))""", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectPathRegex();

    [GeneratedRegex("""(?<=^|\s)"?-batchMode\b|\bAssetImportWorker""", RegexOptions.IgnoreCase)]
    private static partial Regex BackgroundRegex();

    private static IEnumerable<(int, string)> ReadUnityProcesses()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var process in Process.GetProcessesByName("Unity"))
        {
            using (process)
            {
                if (ReadCommandLine(process.Id) is { } commandLine) yield return (process.Id, commandLine);
            }
        }
    }

    /// <summary>指定したプロセスの起動引数。読めなければnull。Windows専用。</summary>
    public static string? ReadCommandLine(int processId)
    {
        const int queryLimitedInformation = 0x1000;
        const int commandLineInformation = 60;

        var handle = OpenProcess(queryLimitedInformation, false, processId);
        if (handle == 0) return null;
        var buffer = nint.Zero;
        try
        {
            NtQueryInformationProcess(handle, commandLineInformation, 0, 0, out var size);
            if (size <= 0) return null;

            buffer = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(handle, commandLineInformation, buffer, size, out _) != 0) return null;

            var text = Marshal.PtrToStructure<UnicodeString>(buffer);
            return text.Buffer == 0 ? null : Marshal.PtrToStringUni(text.Buffer, text.Length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int kind, nint buffer, int size, out int needed);
}
