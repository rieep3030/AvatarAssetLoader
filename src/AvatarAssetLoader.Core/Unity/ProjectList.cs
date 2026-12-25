using System.Text.Json;

namespace AvatarAssetLoader.Core.Unity;

/// <summary>
/// 読み込み先として登録したプロジェクトの保存先。
/// 外付けドライブを外しているなどで開けないものは、一覧には出さず、保存した場所だけを残す。
/// </summary>
public sealed class ProjectList(string filePath)
{
    private List<string> _missing = [];

    public IReadOnlyList<UnityProject> Load()
    {
        if (!File.Exists(filePath)) return [];
        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(filePath)) ?? [];
            var found = paths.Select(p => (Path: p, Project: UnityProject.TryOpen(p))).ToList();
            _missing = found.Where(f => f.Project is null).Select(f => f.Path).ToList();
            return found.Select(f => f.Project).OfType<UnityProject>().ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void Save(IEnumerable<UnityProject> projects)
    {
        // 開けるようになったものは、一覧から外したときに消せるよう、残す対象から外す
        var paths = projects.Select(p => p.FolderPath).ToList();
        _missing.RemoveAll(m => paths.Contains(Path.TrimEndingDirectorySeparator(m), StringComparer.OrdinalIgnoreCase));

        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var working = filePath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(paths.Concat(_missing)));
        File.Move(working, filePath, overwrite: true);
    }
}
