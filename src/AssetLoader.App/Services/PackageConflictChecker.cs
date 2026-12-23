using AssetLoader.Models;

namespace AssetLoader.Services;

public static class PackageConflictChecker
{
    /// <summary>結合前に、内容が食い違うアセットを列挙する。内容まで同一の重複は警告しない。</summary>
    public static IReadOnlyList<string> Check(IEnumerable<AssetFile> packages)
    {
        var all = packages.SelectMany(p => p.Entries.Select(e => (Package: p.Name, Entry: e))).ToList();

        var sameGuid = all.GroupBy(x => x.Entry.Guid)
            .Where(g => g.Select(x => (x.Entry.ContentHash, x.Entry.Path)).Distinct().Count() > 1)
            .Select(g => $"同じアセットで内容が異なります: {g.First().Entry.Path}（{Names(g)}）");

        var samePath = all.GroupBy(x => x.Entry.Path, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(x => x.Entry.Guid).Distinct().Count() > 1)
            .Select(g => $"別のアセットが同じ保存先を使います: {g.Key}（{Names(g)}）");

        return sameGuid.Concat(samePath).ToList();

        static string Names(IEnumerable<(string Package, PackageEntry Entry)> items) =>
            string.Join("、", items.Select(x => x.Package).Distinct());
    }
}
