using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

/// <summary>アバターに対応する衣装と髪型を探し、それぞれの「対応アバター」に対象のアバターを追加する。</summary>
public sealed partial class CompatibleViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly BoothClient _booth;
    private readonly AppLog _log;
    private readonly string _avatar;
    private readonly Action<string> _closed;
    private readonly AvatarNames _names;
    private readonly List<(int BoothId, List<Asset> Assets)> _rest = []; // BOOTHで確認するアセットを商品IDごとにまとめる
    private readonly bool _useBooth;
    private CancellationTokenSource? _running;
    private int _missing; // 商品ページが見つからなかった件数

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isBusy;

    /// <summary>確認を停止した原因を示すエラーメッセージ。エラーがなければ空文字列。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(IsStopped), nameof(Progress))]
    private string _error = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    private int _checked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(FoundText))]
    private int _found;

    /// <param name="closed">画面を閉じるときに検索結果のメッセージを受け取るコールバック。</param>
    public CompatibleViewModel(AssetLibrary library, BoothClient booth, bool useBooth, AppLog log, string avatar, Action<string> closed)
    {
        (_library, _booth, _useBooth, _log, _avatar, _closed) = (library, booth, useBooth, log, avatar, closed);
        var assets = library.Store.GetAssets();
        _names = new AvatarNames(library.Store.GetAvatars().Select(a => (a.Name, assets.FirstOrDefault(e => e.Id == a.AssetId)?.Info.Title)));
    }

    public string Heading => $"「{_avatar}」に対応する衣装・髪型を探す";
    public string FoundText => Found > 0 ? $"登録済みの情報から、対応する衣装・髪型が{Found}件見つかりました。それぞれの「対応アバター」にこのアバターを追加しました。" : "登録済みの情報からは、対応する衣装・髪型が見つかりませんでした。";
    public string RestText => $"残りの{Total}件は、BOOTHの商品ページで対応状況を確認できます。";
    public string TimeText => $"サーバーの負荷を抑えるため、1秒以上の間隔を空けて1件ずつ確認します（所要時間の目安：{(Total <= 40 ? "1分以内" : $"約{Math.Ceiling(Total * 1.5 / 60)}分")}）。途中で中止しても、それまでに追加した情報は残ります。";
    public string Progress => $"{(IsStopped ? "確認を停止しました。" : "BOOTHで確認しています…")} {Checked} / {Total}件（見つかった衣装・髪型：{Found}件）";
    public int Total => _rest.Count;
    public bool IsStopped => Error.Length > 0;
    public bool IsAsking => !IsBusy && !IsStopped;
    private bool CanStart => !IsBusy;

    /// <summary>アセット名、タグ、取得済みの商品情報から探す。BOOTHで追加の確認を行わない場合は、結果を通知する。</summary>
    /// <returns>BOOTHでの確認を利用者に提案する場合はtrue。</returns>
    public bool FindSaved()
    {
        var rest = new Dictionary<int, List<Asset>>();
        foreach (var asset in _library.Store.GetAssets())
        {
            if (asset.Info.Category == LibraryStore.AvatarCategory) continue; // 編集と統合と同じく、アバターには対応アバターを付けない
            var saved = asset.Info.BoothId is { } id ? _booth.FindFetched(id) ?? _booth.FindItem(id) : null;
            if (!IsTarget(asset.Info.Category) && !IsTarget(BoothCategory.ToLibrary(saved?.Category ?? ""))) continue;
            if (asset.Info.Avatars.Contains(_avatar, StringComparer.OrdinalIgnoreCase)) continue;
            if (IsCompatible(asset, saved)) Add(asset);
            // アプリの起動後に取得した商品は、商品説明も確認済み
            else if (asset.Info.BoothId is { } boothId && _booth.FindFetched(boothId) is null)
            {
                if (!rest.TryGetValue(boothId, out var same)) rest[boothId] = same = [];
                same.Add(asset);
            }
        }
        _rest.AddRange(rest.Select(r => (r.Key, r.Value)));
        _log.Info($"Compatible assets searched. avatar=\"{_avatar}\" found={Found} rest={Total}");
        if (Total > 0 && _useBooth) return true;
        Close(Total > 0 ? $"「BOOTHから商品情報を取得する」がオフのため、商品ページ{Total}件は未確認です。" : null);
        return false;
    }

    private static bool IsTarget(string? category) => category is "衣装" or "髪型";

    // 利用者が付けた名前とタグからも探す。どちらかに非対応とあれば除くため、商品情報とまとめて調べる
    private bool IsCompatible(Asset asset, BoothItem? item)
    {
        item ??= new BoothItem(0, "", "", "", [], null);
        return (item with { Tags = [.. item.Tags, asset.Info.Title, .. asset.Info.Tags] }).FindAvatars([_avatar], _names).Count > 0;
    }

    private void Add(Asset asset)
    {
        _library.Store.Update(asset.Id, asset.Info with { Avatars = [.. asset.Info.Avatars, _avatar] });
        Found++;
    }

    /// <summary>BOOTHで対応状況を確認する。エラー後に再実行すると、未確認の商品から再開する。</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Error = "";
        string? note = null;
        try
        {
            foreach (var (id, assets) in _rest.Skip(Checked))
            {
                try
                {
                    var item = _booth.FindFetched(id) ?? await _booth.FetchItemAsync(id, cts.Token, isCheck: true);
                    // 確認の済んだアセットを順に除外し、再実行時の重複追加を防ぐ
                    for (; assets.Count > 0; assets.RemoveAt(0))
                        if (IsCompatible(assets[0], item)) Add(assets[0]);
                }
                catch (BoothException ex) when (ex.InnerException is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
                {
                    _missing++;
                }
                Checked++;
            }
        }
        catch (OperationCanceledException)
        {
            note = $"確認を中止しました。残りの{Total - Checked}件は確認していません。";
        }
        catch (Exception ex) when (ex is BoothException or LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
            // 通信に失敗した場合に備え、自動で再試行せずに利用者の操作を待つ
            _log.Error("Compatible asset search stopped.", ex);
            Error = ex.Message;
            IsBusy = false;
            return;
        }
        finally
        {
            _running = null; // 閉じる直前に確認画面が再表示されないよう、ここではIsBusyを変更しない
        }
        _log.Info($"Compatible assets checked on BOOTH. avatar=\"{_avatar}\" found={Found} checked={Checked} total={Total} missing={_missing}");
        Close(note);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else Close($"BOOTHで未確認の商品が残り{Total - Checked}件あります。");
    }

    private void Close(string? note)
    {
        var lines = new List<string> { Found > 0 ? $"衣装・髪型{Found}件の「対応アバター」に「{_avatar}」を追加しました。" : $"「{_avatar}」に対応する衣装・髪型は見つかりませんでした。" };
        if (_missing > 0) lines.Add($"{_missing}件は、BOOTHの商品ページが見つからなかったため確認できませんでした。");
        if (note is not null) lines.Add(note);
        _closed(string.Join("\n", lines));
    }
}
