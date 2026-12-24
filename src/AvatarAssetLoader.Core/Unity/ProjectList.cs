using System.Text.Json;

namespace AvatarAssetLoader.Core.Unity;

/// <summary>読み込み先として登録したプロジェクトの保存先。</summary>
public sealed class ProjectList(string filePath)
{
    public IReadOnlyList<UnityProject> Load()
    {
        if (!File.Exists(filePath)) return [];
        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(filePath)) ?? [];
            return paths.Select(UnityProject.TryOpen).OfType<UnityProject>().ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void Save(IEnumerable<UnityProject> projects)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var working = filePath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(projects.Select(p => p.FolderPath)));
        File.Move(working, filePath, overwrite: true);
    }
}
