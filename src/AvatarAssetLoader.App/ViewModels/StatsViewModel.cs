using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

/// <summary>上に並べる登録数。</summary>
public sealed record StatsTotal(string Name, int Count);

/// <summary>横棒1本分。</summary>
/// <param name="Max">同じ表の中でいちばん大きい値。棒の長さの基準にする。</param>
public sealed record StatsRow(string Name, string Label, double Value, double Max);

/// <summary>設定画面の統計情報。容量を計算する間も操作できるよう、登録数を先に出す。</summary>
public sealed partial class StatsViewModel(AssetLibrary library, AppLog log) : ObservableObject
{
    private const int MaxShops = 10;
    private const string Other = "その他";

    // カテゴリの名前で分ける。ここにない名前は「その他」に数える
    private static readonly (string Name, string[] Categories)[] Groups =
    [
        ("アバター素体", [LibraryStore.AvatarCategory]),
        ("アバター関連アセット", ["衣装", "髪型", "アクセサリー", "ギミック", "テクスチャ"]),
        ("ワールドアセット", ["ワールド"]),
        ("ワールド関連アセット", ["ワールド関連"]),
    ];

    private CancellationTokenSource? _running;

    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _sizeNote = "";
    [ObservableProperty] private IReadOnlyList<StatsTotal> _totals = [];
    [ObservableProperty] private IReadOnlyList<StatsRow> _categories = [];
    [ObservableProperty] private IReadOnlyList<StatsRow> _shops = [];
    [ObservableProperty] private IReadOnlyList<StatsRow> _sizes = [];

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
        }
        catch (Exception ex) when (ex is SqliteException or LibraryException)
        {
            log.Error("Failed to read the library for the statistics.", ex);
            Note = $"登録データを読み取れませんでした。{ex.Message}";
            return;
        }
        Totals = CountGroups(assets);
        Categories = CountRows(assets.Select(a => a.Info.Category));
        Shops = [.. CountRows(assets.Select(a => a.Info.Shop)).Take(MaxShops)];
        Sizes = [];
        SizeNote = "計算中…";

        var files = library.Files;
        try
        {
            var (sizes, missing) = await Task.Run(() => GetSizes(files, assets, ct), ct);
            if (ct.IsCancellationRequested) return;
            Sizes = Rows(sizes, bytes => FileSize.Format((long)bytes));
            SizeNote = "";
            if (missing > 0) Note = $"ファイルが見つからないアセットが{missing}件あります。見つからないファイルは使用量に含まれません。";
        }
        catch (OperationCanceledException)
        {
            // 画面を離れたか、数え直しが始まった
        }
    }

    private static List<StatsTotal> CountGroups(IReadOnlyList<Asset> assets)
    {
        var totals = Groups.Select(g => new StatsTotal(g.Name, assets.Count(a => g.Categories.Contains(a.Info.Category)))).ToList();
        return [new StatsTotal("アセット登録数", assets.Count), .. totals, new StatsTotal(Other, assets.Count - totals.Sum(t => t.Count))];
    }

    /// <summary>名前ごとに数える。空の名前は除く。</summary>
    private static List<StatsRow> CountRows(IEnumerable<string> names) =>
        Rows(names.Where(n => n.Length > 0).GroupBy(n => n).Select(g => (g.Key, (double)g.Count())), count => $"{count}");

    /// <summary>大きい順に並べる。0のものは除く。</summary>
    private static List<StatsRow> Rows(IEnumerable<(string Name, double Value)> values, Func<double, string> format)
    {
        var sorted = values.Where(v => v.Value > 0).OrderByDescending(v => v.Value).ThenBy(v => v.Name, StringComparer.CurrentCulture).ToList();
        return [.. sorted.Select(v => new StatsRow(v.Name, format(v.Value), v.Value, sorted[0].Value))];
    }

    /// <summary>管理フォルダにコピーしたファイルの容量を、カテゴリごとに合計する。</summary>
    private static (List<(string, double)> Sizes, int Missing) GetSizes(AssetFileStore files, IReadOnlyList<Asset> assets, CancellationToken ct)
    {
        var sizes = new Dictionary<string, double>();
        var missing = 0;
        foreach (var asset in assets.Where(a => a.Storage == StorageMode.Copy))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (files.Exists(asset)) sizes[asset.Info.Category] = sizes.GetValueOrDefault(asset.Info.Category) + AssetFolderMover.GetAssetSize(files.GetRoot(asset), ct);
                else missing++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                missing++;
            }
        }
        return ([.. sizes.Select(s => (s.Key, s.Value))], missing);
    }
}
