using System.Text.Json;

namespace AvatarAssetLoader.Core.Unity;

/// <summary>連携スクリプトの自動追加に関する設定。</summary>
public sealed class BridgeSettings
{
    /// <summary>未導入のプロジェクトへ、確認せずに追加する。</summary>
    public bool AutoInstall { get; set; }

    /// <summary>利用者が取り外したため、自動追加も確認もしないプロジェクト。</summary>
    public List<string> Excluded { get; set; } = [];

    public bool IsExcluded(UnityProject project) => Excluded.Contains(project.FolderPath, StringComparer.OrdinalIgnoreCase);

    public void SetExcluded(UnityProject project, bool excluded)
    {
        Excluded.RemoveAll(p => string.Equals(p, project.FolderPath, StringComparison.OrdinalIgnoreCase));
        if (excluded) Excluded.Add(project.FolderPath);
    }

    public static BridgeSettings Load(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? JsonSerializer.Deserialize<BridgeSettings>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public void Save(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var working = filePath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(this));
        File.Move(working, filePath, overwrite: true);
    }
}
