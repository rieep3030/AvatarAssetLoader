using AssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;

namespace AssetLoader.ViewModels;

/// <summary>横棒1本分の件数。</summary>
/// <param name="Max">同じ表の中でいちばん多い件数。棒の長さの基準にする。</param>
public sealed record StatsRow(string Name, int Count, int Max);

/// <summary>設定画面の統計情報。ファイルを数える間も操作できるよう、件数を先に出す。</summary>
public sealed partial class StatsViewModel(AssetLibrary library) : ObservableObject
{
    private const int MaxShops = 10;
    private const string Counting = "計算中…";
    private const string Unknown = "確認できません";

    private CancellationTokenSource? _running;

    [ObservableProperty] private string _assetCount = "";
    [ObservableProperty] private string _avatarCount = "";
    [ObservableProperty] private string _packageCount = "";
    [ObservableProperty] private string _size = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private IReadOnlyList<StatsRow> _categories = [];
    [ObservableProperty] private IReadOnlyList<StatsRow> _shops = [];

    public void Cancel()
    {
        _running?.Cancel();
        _running = null;
    }

    public async Task LoadAsync()
    {
        Cancel();
        var ct = (_running = new CancellationTokenSource()).Token;
        Note = "";
        IReadOnlyList<Asset> assets;
        try
        {
            assets = library.Store.GetAssets();
            AvatarCount = $"{library.Store.GetAvatars().Count}体";
        }
        catch (Exception ex) when (ex is SqliteException or LibraryException)
        {
            Note = $"登録データを読み取れませんでした。{ex.Message}";
            return;
        }
        AssetCount = $"{assets.Count}件";
        Categories = Rows(assets.Select(a => a.Info.Category));
        Shops = [.. Rows(assets.Select(a => a.Info.Shop)).Take(MaxShops)];
        PackageCount = Size = Counting;

        var files = library.Files;
        string size;
        try
        {
            size = await Task.Run(() => GetSize(files.Folder, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return; // 画面を離れたか、数え直しが始まった
        }
        if (ct.IsCancellationRequested) return;
        Size = size;

        var (packages, missing) = (0, 0);
        foreach (var asset in assets)
        {
            try
            {
                packages += (await files.ListAsync(asset)).Count(f => f.IsPackage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                missing++;
            }
            if (ct.IsCancellationRequested) return;
        }
        PackageCount = $"{packages}個";
        if (missing > 0) Note = $"ファイルが見つからないアセットが{missing}件あり、unitypackageの数に含まれていません。";
    }

    /// <summary>名前ごとに数え、多い順に並べる。空の名前は除く。</summary>
    private static List<StatsRow> Rows(IEnumerable<string> names)
    {
        var groups = names.Where(n => n.Length > 0).GroupBy(n => n)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCulture).ToList();
        return [.. groups.Select(g => new StatsRow(g.Key, g.Count(), groups[0].Count()))];
    }

    private static string GetSize(string folder, CancellationToken ct)
    {
        // 外付けドライブを外しているときに、0と表示しない
        if (!Directory.Exists(Path.GetPathRoot(Path.GetFullPath(folder)))) return Unknown;
        try
        {
            return FileSize.Format(AssetFolderMover.GetSize(folder, ct));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unknown;
        }
    }
}
