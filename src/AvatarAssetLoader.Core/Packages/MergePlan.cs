namespace AvatarAssetLoader.Core.Packages;

public enum ConflictKind
{
    /// <summary>GUIDが同じで、内容か保存先が違う。</summary>
    DifferentContent,
    /// <summary>保存先が同じで、GUIDが違う。</summary>
    SharedPath,
}

public sealed record PackageConflict(ConflictKind Kind, string Path, IReadOnlyList<string> Packages, string Winner);

/// <summary>Unityの中で動くスクリプトや、プロジェクトの設定を含むパッケージ。</summary>
public sealed record PackageNotice(string Package, int Scripts, int Settings);

/// <summary>結合時に、どのパッケージのどのアセットを使うかの計画。後ろのパッケージを優先する。</summary>
public sealed class MergePlan
{
    private readonly Dictionary<string, int> _source;

    private MergePlan(IReadOnlyList<UnityPackage> packages, Dictionary<string, int> source, IReadOnlyList<PackageConflict> conflicts)
    {
        Packages = packages;
        _source = source;
        Conflicts = conflicts;
    }

    public IReadOnlyList<UnityPackage> Packages { get; }
    public IReadOnlyList<PackageConflict> Conflicts { get; }
    public int AssetCount => _source.Count;

    /// <summary>結合するとどのパッケージのものか分からなくなるため、先に知らせるもの。</summary>
    public IReadOnlyList<PackageNotice> Notices => Packages
        .Select(p => new PackageNotice(p.Name, p.Assets.Count(IsScript), p.Assets.Count(IsSetting)))
        .Where(n => n.Scripts + n.Settings > 0).ToList();

    private static bool IsScript(PackageAsset a) =>
        !a.IsFolder && (a.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || a.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

    private static bool IsSetting(PackageAsset a) => !a.IsFolder && a.Path.StartsWith("ProjectSettings/", StringComparison.OrdinalIgnoreCase);

    internal bool Uses(int packageIndex, string guid) => _source.TryGetValue(guid, out var i) && i == packageIndex;

    public static MergePlan Create(IReadOnlyList<UnityPackage> packages)
    {
        var all = packages.SelectMany((p, i) => p.Assets.Select(a => (Index: i, Asset: a))).ToList();
        var conflicts = new List<PackageConflict>();
        var winners = new List<(int Index, PackageAsset Asset)>();

        foreach (var group in all.GroupBy(x => x.Asset.Guid))
        {
            var winner = group.MaxBy(x => x.Index);
            winners.Add(winner);

            // フォルダの重なりは中身に影響しないので警告しない
            if (group.Any(x => !x.Asset.IsFolder) && group.Select(x => (x.Asset.ContentHash, x.Asset.Path)).Distinct().Count() > 1)
                conflicts.Add(Conflict(ConflictKind.DifferentContent, winner, group.Select(x => x.Index)));
        }

        var source = new Dictionary<string, int>();
        foreach (var group in winners.GroupBy(x => x.Asset.Path, StringComparer.OrdinalIgnoreCase))
        {
            var last = group.Max(x => x.Index);
            foreach (var x in group.Where(x => x.Index == last)) source[x.Asset.Guid] = x.Index;

            if (group.Any(x => !x.Asset.IsFolder) && group.Select(x => x.Index).Distinct().Count() > 1)
                conflicts.Add(Conflict(ConflictKind.SharedPath, group.First(x => x.Index == last), group.Select(x => x.Index)));
        }

        return new MergePlan(packages, source, conflicts);

        PackageConflict Conflict(ConflictKind kind, (int Index, PackageAsset Asset) winner, IEnumerable<int> indexes) =>
            new(kind, winner.Asset.Path, indexes.Distinct().Order().Select(i => packages[i].Name).ToList(), packages[winner.Index].Name);
    }
}
