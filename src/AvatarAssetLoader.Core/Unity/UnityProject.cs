namespace AvatarAssetLoader.Core.Unity;

/// <summary>読み込み先のUnityプロジェクト。</summary>
public sealed record UnityProject(string FolderPath, string Version)
{
    public string Name => Path.GetFileName(FolderPath);

    public bool IsSameFolder(UnityProject other) => string.Equals(FolderPath, other.FolderPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>Unityプロジェクトのフォルダでなければnullを返す。</summary>
    public static UnityProject? TryOpen(string folderPath)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            var versionFile = Path.Combine(full, "ProjectSettings", "ProjectVersion.txt");
            if (!Directory.Exists(Path.Combine(full, "Assets")) || !File.Exists(versionFile)) return null;

            const string key = "m_EditorVersion:";
            var line = File.ReadLines(versionFile).FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal));
            return new UnityProject(full, line?[key.Length..].Trim() ?? "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
