using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

/// <summary>アバターに対応する衣装と髪型を探し、見つかったものの対応アバターに追加する。</summary>
public sealed partial class CompatibleViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly BoothClient _booth;
    private readonly AppLog _log;
    private readonly string _avatar;
    private readonly Action<string> _closed;
    private readonly AvatarNames _names;
    private readonly List<(int BoothId, List<Asset> Assets)> _rest = []; // BOOTHで確かめるもの。同じ商品は1回で済ませる
    private readonly bool _useBooth;
    private CancellationTokenSource? _running;
    private int _missing; // 商品ページがなくなっていた商品の数

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isBusy;

    /// <summary>エラーで止まった理由。止まっていなければ空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(IsStopped), nameof(Progress))]
    private string _error = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    private int _checked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(FoundText))]
    private int _found;

    /// <param name="closed">閉じるときに、利用者に伝える文を渡して呼ぶ。</param>
    public CompatibleViewModel(AssetLibrary library, BoothClient booth, bool useBooth, AppLog log, string avatar, Action<string> closed)
    {
        (_library, _booth, _useBooth, _log, _avatar, _closed) = (library, booth, useBooth, log, avatar, closed);
        var assets = library.Store.GetAssets();
        _names = new AvatarNames(library.Store.GetAvatars().Select(a => (a.Name, assets.FirstOrDefault(e => e.Id == a.AssetId)?.Info.Title)));
    }

    public string Heading => $"「{_avatar}」に対応するアセットを探す";
    public string FoundText => Found > 0 ? $"保存済みの商品情報から{Found}件見つかり、対応アバターに追加しました。" : "保存済みの商品情報からは見つかりませんでした。";
    public string RestText => $"残りの{Total}件は、BOOTHの商品ページで確認できます。";
    public string TimeText => $"サーバーに負荷をかけないよう、1秒以上の間隔を空けて1件ずつ確認します（目安: {(Total <= 40 ? "1分以内" : $"約{Math.Ceiling(Total * 1.5 / 60)}分")}）。途中で中止しても、見つかった分は残ります。";
    public string Progress => $"{(IsStopped ? "確認を停止しました。" : "BOOTHで確認しています…")} {Checked} / {Total}件（見つかったアセット: {Found}件）";
    public int Total => _rest.Count;
    public bool IsStopped => Error.Length > 0;
    public bool IsAsking => !IsBusy && !IsStopped;
    private bool CanStart => !IsBusy;

    /// <summary>保存済みの情報だけで探す。BOOTHで確かめるものがなければ、結果を伝えて終わる。</summary>
    /// <returns>BOOTHで確かめるかどうかを、利用者に聞く必要があるか。</returns>
    public bool FindSaved()
    {
        var rest = new Dictionary<int, List<Asset>>();
        foreach (var asset in _library.Store.GetAssets())
        {
            var saved = asset.Info.BoothId is { } id ? _booth.FindFetched(id) ?? _booth.FindItem(id) : null;
            if (!IsTarget(asset.Info.Category) && !IsTarget(BoothCategory.ToLibrary(saved?.Category ?? ""))) continue;
            if (asset.Info.Avatars.Contains(_avatar, StringComparer.OrdinalIgnoreCase)) continue;
            // 利用者が付けた名前とタグからも探す
            if (IsCompatible(new BoothItem(0, asset.Info.Title, "", "", asset.Info.Tags, null)) || (saved is not null && IsCompatible(saved))) Add(asset);
            // このアプリを開いてから取得した商品は、商品説明まで確かめてある
            else if (asset.Info.BoothId is { } boothId && _booth.FindFetched(boothId) is null)
            {
                if (!rest.TryGetValue(boothId, out var same)) rest[boothId] = same = [];
                same.Add(asset);
            }
        }
        _rest.AddRange(rest.Select(r => (r.Key, r.Value)));
        _log.Info($"Compatible assets searched. avatar=\"{_avatar}\" found={Found} rest={Total}");
        if (Total > 0 && _useBooth) return true;
        Close(Total > 0 ? $"BOOTHからの取得がオフのため、{Total}件は商品ページを確認していません。" : null);
        return false;
    }

    private static bool IsTarget(string? category) => category is "衣装" or "髪型";

    private bool IsCompatible(BoothItem item) => item.FindAvatars([_avatar], _names).Count > 0;

    private void Add(Asset asset)
    {
        _library.Store.Update(asset.Id, asset.Info with { Avatars = [.. asset.Info.Avatars, _avatar] });
        Found++;
    }

    /// <summary>BOOTHで確かめる。エラーで止まった後は、続きから行う。</summary>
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
                    if (IsCompatible(_booth.FindFetched(id) ?? await _booth.FetchItemAsync(id, cts.Token, isCheck: true)))
                    {
                        // 途中で保存できなくても、再実行で同じアセットに二度追加しない
                        for (; assets.Count > 0; assets.RemoveAt(0)) Add(assets[0]);
                    }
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
            // つながらないときに続けると、失敗する通信を繰り返すことになる。続けるかどうかは利用者が決める
            _log.Error("Compatible asset search stopped.", ex);
            Error = ex.Message;
            IsBusy = false;
            return;
        }
        finally
        {
            _running = null; // 閉じるまでの間に確認の画面へ戻って見えないよう、IsBusyは戻さない
        }
        _log.Info($"Compatible assets checked on BOOTH. avatar=\"{_avatar}\" found={Found} checked={Checked} total={Total} missing={_missing}");
        Close(note);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else Close($"残りの{Total - Checked}件は、BOOTHの商品ページを確認していません。");
    }

    private void Close(string? note)
    {
        var lines = new List<string> { Found > 0 ? $"対応する衣装・髪型{Found}件に「{_avatar}」を追加しました！" : $"「{_avatar}」に対応する衣装・髪型は見つかりませんでした。" };
        if (_missing > 0) lines.Add($"{_missing}件は、BOOTHの商品ページが見つからないため確認できませんでした。");
        if (note is not null) lines.Add(note);
        _closed(string.Join("\n", lines));
    }
}
