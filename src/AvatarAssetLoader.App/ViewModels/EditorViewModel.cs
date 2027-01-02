using System.Collections.ObjectModel;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

public sealed partial class AvatarChoice(string name, bool isChecked) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool _isChecked = isChecked;
}

/// <summary>BOOTHの商品。検索の候補と、選んだ商品に使う。</summary>
public sealed partial class BoothCard(int id, string name, string shop, string category, string? imageUrl) : ObservableObject
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public string Detail { get; } = string.Join("・", new[] { shop, category }.Where(t => t.Length > 0));
    public string? ImageUrl { get; } = imageUrl;
    [ObservableProperty] private Bitmap? _image;
}

/// <summary>取り直したときに、今の登録と違う項目。</summary>
public sealed partial class BoothChange(string name, string current, string latest, bool isChecked, Action apply) : ObservableObject
{
    public string Name { get; } = name;
    public string Current { get; } = current;
    public string Latest { get; } = latest;
    public Bitmap? CurrentImage { get; init; }
    public Bitmap? LatestImage { get; init; }
    public Action Apply { get; } = apply;
    [ObservableProperty] private bool _isChecked = isChecked;
}

/// <summary>アセットの新規登録と編集。</summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly BoothClient _booth;
    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly Asset? _editing;
    private readonly IReadOnlyList<Asset> _existing;
    private readonly AvatarNames _names;
    private readonly Action<Guid?, string> _closed;
    private readonly Action<string>? _addPending;
    private readonly Action? _clearPending;
    private CancellationTokenSource? _running;

    // BOOTHからの取得。商品情報の後に画像を取得する
    private CancellationTokenSource? _fetchCancel;
    private Task _fetch = Task.CompletedTask;
    private int? _fetchId;
    private bool _isItemPending;
    private Filled? _filled;
    private List<AvatarChoice> _namedAvatars = []; // フォルダ名から印を付けたもの

    // 検索。候補の後に、候補の画像を1枚ずつ取得する
    private CancellationTokenSource? _searchCancel;
    private bool _isSearched;
    private bool _isSearching;
    private string _automaticSearch = "";

    // 取り直した内容。保存するときに書き込む
    private BoothItem? _newItem;
    private byte[]? _newImage;
    private (BoothItem? Item, byte[]? Image) _beforeCompare;

    /// <summary>自動で入力した内容と、元の内容。カテゴリとタグは、入力しなかった場合はnull。</summary>
    private sealed record Filled(string Title, string Shop, string? Category, string? Tags, IReadOnlyList<AvatarChoice> Avatars, string OldTitle, string OldShop);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource), nameof(IsChoosing))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _sourcePath = "";

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _shop = "";
    [ObservableProperty] private string _boothId = "";
    [ObservableProperty] private string _boothMessage = "";
    [ObservableProperty] private string _avatarNote = "";

    /// <summary>入力に使った商品。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCandidates), nameof(CanUndo), nameof(CanRefresh))]
    private BoothCard? _picked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCandidates), nameof(CanUndo), nameof(CanRefresh))]
    private bool _isFetching;

    /// <summary>「再取得」を続けて押せないように、終わってから少しの間止めているか。長さは、画面の円のアニメーションと合わせる。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isCoolingDown;

    /// <summary>自動で取得できなかったか。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSearchInBrowser))]
    private bool _isAutoFailed;

    [ObservableProperty] private bool _isComparing;
    [ObservableProperty] private string _sameNote = "";

    [ObservableProperty] private string? _category;
    [ObservableProperty] private string _newCategory = "";
    [ObservableProperty] private string _avatarName = "";
    [ObservableProperty] private string _newAvatar = "";
    [ObservableProperty] private string _tags = "";
    [ObservableProperty] private string _memo = "";
    [ObservableProperty] private bool _isCopy = true;
    [ObservableProperty] private bool _isReference;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStorage))]
    private bool _canReference = true;

    /// <summary>この後に登録するものの数。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingNote), nameof(HasPending))]
    private int _pendingCount;

    [ObservableProperty] private string _notice = "";

    /// <summary>BOOTHの商品IDが同じアセットのうち、統合できるものを登録日の新しい順に並べた一覧。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMerge), nameof(HasMergeChoice))]
    private IReadOnlyList<Asset> _mergeTargets = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMerging), nameof(MergeLabel), nameof(SaveLabel), nameof(ShowStorage), nameof(ShowAvatars), nameof(ShowAvatarName))]
    private Asset? _mergeTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMerging), nameof(SaveLabel), nameof(ShowStorage), nameof(ShowAvatars), nameof(ShowAvatarName))]
    private bool _isMerge = true;

    [ObservableProperty] private bool _isSeparate;

    /// <summary>アバターの保存後に対応する衣装と髪型を探すかどうか。</summary>
    [ObservableProperty] private bool _searchCompatible;

    /// <summary>上書きの確認画面を表示しているかどうか。</summary>
    [ObservableProperty] private bool _isAskingOverwrite;
    [ObservableProperty] private IReadOnlyList<string> _overwriteFiles = [];
    private TaskCompletionSource<bool>? _overwriteAnswer;

    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _progress = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(PickFolderCommand), nameof(PickFileCommand))]
    private bool _isBusy;

    /// <param name="closed">閉じるときに呼ぶ。保存した場合はアセットのIDと、利用者に伝える文を渡す。</param>
    /// <param name="addPending">この後に登録するものとして加える。</param>
    /// <param name="clearPending">この後に登録するものを、すべてやめる。</param>
    public EditorViewModel(AssetLibrary library, BoothClient booth, string boothSettingsPath, IShell shell, AppLog log, Asset? editing, Action<Guid?, string> closed, Action<string>? addPending = null, Action? clearPending = null)
    {
        (_library, _shell, _log, _closed) = (library, shell, log, closed);
        (_booth, _addPending, _clearPending) = (booth, addPending, clearPending);
        UseBooth = BoothSettings.Load(boothSettingsPath).Enabled;
        SearchCompatible = editing is null;
        _existing = library.Store.GetAssets();
        // 一覧の内容は、読み直しに失敗すると古いままになる。それを元に保存すると、後から加わった内容が消える
        _editing = editing = editing is null ? null : _existing.FirstOrDefault(a => a.Id == editing.Id) ?? throw MainViewModel.NotFound(editing.Info.Title);
        _names = new AvatarNames(library.Store.GetAvatars().Select(a => (a.Name, _existing.FirstOrDefault(e => e.Id == a.AssetId)?.Info.Title)));
        Categories = [.. library.Store.GetCategories()];
        var info = editing?.Info;
        Avatars = [.. library.Store.GetAvatars().Where(a => a.AssetId is null || a.AssetId != editing?.Id)
            .Select(a => new AvatarChoice(a.Name, info?.Avatars.Contains(a.Name) == true))];
        if (info is null) return;

        Title = info.Title;
        Shop = info.Shop;
        BoothId = info.BoothId?.ToString() ?? "";
        Category = info.Category;
        AvatarName = info.AvatarName ?? "";
        Tags = string.Join(" ", info.Tags);
        Memo = info.Memo;
        ShowRegistered();
    }

    public ObservableCollection<string> Categories { get; }
    public ObservableCollection<AvatarChoice> Avatars { get; }

    /// <summary>フォルダ名に複数あった商品IDの候補。</summary>
    public ObservableCollection<int> IdCandidates { get; } = [];

    /// <summary>検索で見つかった商品。</summary>
    public ObservableCollection<BoothCard> Candidates { get; } = [];
    public ObservableCollection<BoothChange> Changes { get; } = [];

    private bool UseBooth { get; }
    public bool HasCandidates => UseBooth && Candidates.Count > 0 && Picked is null && !IsFetching;
    public bool CanUndo => Picked is not null && _filled is not null && !IsFetching;
    public bool CanRefresh => UseBooth && !IsFetching && Picked is not null && Picked.Id == _editing?.Info.BoothId;
    public bool CanSearchInBrowser => IsAutoFailed || !UseBooth || ((!IsNew || IdCandidates.Count > 0) && BoothId.Trim().Length == 0);

    public bool HasPending => PendingCount > 0;
    public string PendingNote => $"登録待ち: あと{PendingCount}件";
    public bool IsNew => _editing is null;
    public string Heading => IsNew ? "アセットを登録" : "アセットを編集";
    public string SaveLabel => IsMerging ? "統合する" : IsNew ? "登録する" : "保存する";

    /// <summary>登録するものを、まだ選んでいないか。</summary>
    public bool IsChoosing => IsNew && !HasSource;
    public bool HasSource => SourcePath.Length > 0;

    /// <summary>圧縮ファイルはコピーでしか登録できないため、選ばせない。</summary>
    public bool ShowStorage => IsNew && CanReference && !IsMerging;
    public bool IsAvatar => Category == LibraryStore.AvatarCategory;
    public bool ShowAvatarName => IsAvatar && !IsMerging;
    public string SearchCompatibleLabel => $"{(IsNew ? "登録" : "保存")}後に対応する衣装・髪型を探す";
    public bool ShowAvatars => IsMerging ? MergeTarget!.Info.Category != LibraryStore.AvatarCategory : !IsAvatar;

    public bool CanMerge => MergeTargets.Count > 0;
    public bool HasMergeChoice => MergeTargets.Count > 1;
    public bool IsMerging => IsMerge && MergeTarget is not null;
    public string MergeLabel => $"「{MergeTarget?.Info.Title}」に統合する";

    private bool NotBusy => !IsBusy;
    private bool CanSave => !IsBusy && (HasSource || !IsNew);

    partial void OnCategoryChanged(string? value)
    {
        OnPropertyChanged(nameof(IsAvatar));
        OnPropertyChanged(nameof(ShowAvatarName));
        OnPropertyChanged(nameof(ShowAvatars));
    }

    partial void OnBoothIdChanged(string value)
    {
        var id = BoothLink.ParseId(value);
        FindSame(id);
        FetchCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearchInBrowser));

        if (id is not null && id == _fetchId) return;
        (_newItem, _newImage) = (null, null);
        StopFetch();
        ShowRegistered();
        // 商品ページのURLを貼り付けたときは、そのまま取得する。IDの手入力は途中の可能性があるため、ボタンを待つ
        if (id is not null && UseBooth && value.Contains('/')) StartFetch(id.Value);
    }

    /// <summary>同じ商品のアセットを検索し、新規登録時は統合できるものを候補にする。</summary>
    private void FindSame(int? id)
    {
        var same = id is null ? [] : _existing.Where(a => a.Info.BoothId == id && a.Id != _editing?.Id).ToList();
        var targets = IsNew ? same.Where(a => a.Storage == StorageMode.Copy && _library.Files.Exists(a)).ToList() : [];
        if (!targets.SequenceEqual(MergeTargets))
        {
            MergeTargets = targets;
            MergeTarget = targets.FirstOrDefault();
            (IsMerge, IsSeparate) = (true, false);
        }
        Notice = same.Count == 0 || CanMerge ? "" : $"同じ商品IDの「{same[0].Info.Title}」が登録済みです。"
            + (!IsNew ? "" : same[0].Storage == StorageMode.Reference ? "元の場所を参照しているため、統合できません。" : "ファイルが見つからないため、統合できません。");
    }

    // ---- BOOTH

    private bool CanFetch => UseBooth && BoothLink.ParseId(BoothId) is not null;

    [RelayCommand(CanExecute = nameof(CanFetch))]
    private void Fetch()
    {
        if (BoothLink.ParseId(BoothId) is { } id) StartFetch(id);
    }

    [RelayCommand]
    private void ChooseId(int id)
    {
        BoothId = id.ToString();
        if (UseBooth) StartFetch(id);
    }

    [RelayCommand]
    private async Task SearchBooth()
    {
        var words = SearchWords;
        if (words.Length == 0) BoothMessage = "検索する商品名を入力してください。";
        else if (await _shell.OpenUrlAsync(BoothLink.SearchPage(words))) BoothMessage = "検索結果をブラウザで開きました。商品ページのURLを貼り付けてください。";
        else
        {
            _log.Warning("Failed to open the browser.");
            BoothMessage = "ブラウザを開けませんでした。BOOTHで商品を検索し、商品ページのURLを貼り付けてください。";
        }
    }

    private void StartFetch(int id)
    {
        StopSearch(); // 候補の画像を待たずに取得する
        StopFetch();
        _fetchId = id;
        _isItemPending = true;
        IsFetching = true;
        IsAutoFailed = false;
        _fetchCancel = new CancellationTokenSource();
        _fetch = FetchAsync(id, _fetchCancel.Token);
    }

    private void StopFetch()
    {
        _fetchCancel?.Cancel();
        _fetchCancel = null;
        _fetchId = null;
        _isItemPending = false;
        BoothMessage = "";
        Picked = null;
        IsFetching = false;
        CloseChanges();
    }

    /// <summary>登録済みの商品のままなら、その内容を出す。</summary>
    private async void ShowRegistered()
    {
        if (_editing?.Info is not { BoothId: { } id } info || BoothLink.ParseId(BoothId) != id) return;
        var item = FindSaved(id);
        var card = Picked = new BoothCard(id, item?.Name ?? info.Title, item?.Shop ?? info.Shop, item?.Category ?? "", item?.ImageUrl);
        if (_booth.FindImage(id) is { } path)
        {
            var image = await Task.Run(() => AssetItem.LoadImage(path));
            if (Picked == card && card.Image is null) card.Image = image;
            else image?.Dispose();
        }
    }

    private BoothItem? FindSaved(int id)
    {
        try
        {
            return _booth.FindItem(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Failed to read the saved BOOTH item. item={id}", ex);
            return null;
        }
    }

    // ---- 検索

    private string SearchWords => _names.Split(Title).Words;

    private void StartSearch()
    {
        StopSearch();
        _isSearched = true;
        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        if (string.IsNullOrWhiteSpace(_automaticSearch))
        {
            IsAutoFailed = true;
            BoothMessage = "検索する商品名を入力してください。";
            return;
        }
        _searchCancel = new CancellationTokenSource();
        _ = SearchAsync(_automaticSearch, _searchCancel.Token);
    }

    private void StopSearch()
    {
        _searchCancel?.Cancel();
        _searchCancel = null;
        _isSearching = false;
    }

    private async Task SearchAsync(string words, CancellationToken ct)
    {
        _log.Info($"BOOTH search started. words=\"{words}\"");
        BoothMessage = "BOOTHで商品を探しています…";
        IsAutoFailed = false;
        _isSearching = true;
        try
        {
            var found = await _booth.SearchAsync(words, ct);
            ct.ThrowIfCancellationRequested();
            _isSearching = false;
            _log.Info($"BOOTH search finished. count={found.Count}");
            foreach (var c in found) Candidates.Add(new BoothCard(c.Id, c.Name, c.Shop, c.Category, c.ImageUrl));
            OnPropertyChanged(nameof(HasCandidates));
            IsAutoFailed = found.Count == 0;
            BoothMessage = found.Count == 0 ? "BOOTHで商品が見つかりませんでした。ブラウザで検索するか、商品情報を手入力してください。" : "";
            await LoadCandidateImagesAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BoothException or IOException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested) return;
            _isSearching = false;
            _log.Warning("BOOTH search failed.", ex);
            IsAutoFailed = true;
            BoothMessage = $"{ex.Message} 手入力でも登録できます。";
        }
    }

    /// <summary>検索を止めたまま登録できなかったときに、探している表示を消す。通信を増やさないよう、自動では探し直さない。</summary>
    private void ShowStoppedSearch(bool wasSearching)
    {
        if (!wasSearching)
        {
            ResumeImages();
            return;
        }
        BoothMessage = "";
        IsAutoFailed = true;
    }

    private async Task LoadCandidateImagesAsync(CancellationToken ct)
    {
        foreach (var card in Candidates.Where(c => c.Image is null).ToList())
        {
            try
            {
                var bytes = await _booth.DownloadImageAsync(card.ImageUrl, ct);
                ct.ThrowIfCancellationRequested();
                if (bytes is not null) card.Image = await Task.Run(() => AssetItem.LoadImage(bytes), ct);
            }
            catch (BoothException ex)
            {
                _log.Warning($"Failed to load a candidate image. item={card.Id}", ex);
                return; // 名前で選べるため、残りの画像は諦める
            }
        }
    }

    [RelayCommand]
    private void Choose(BoothCard card)
    {
        StartFetch(card.Id);
        BoothId = card.Id.ToString();
    }

    /// <summary>自動で入力した内容を元に戻し、候補を選び直せるようにする。</summary>
    [RelayCommand]
    private void Undo()
    {
        StopFetch();
        ClearFilled();
        BoothId = _editing?.Info.BoothId?.ToString() ?? "";
        ShowRegistered();
        OnPropertyChanged(nameof(HasCandidates));
        if (!IsNew || !UseBooth) return;
        if (!_isSearched && IdCandidates.Count == 0) StartSearch();
        else ResumeImages();
    }

    /// <summary>候補が出ていれば、止めた画像の取得を続ける。</summary>
    private void ResumeImages()
    {
        if (!HasCandidates || Candidates.All(c => c.Image is not null)) return;
        _searchCancel = new CancellationTokenSource();
        _ = ResumeImagesAsync(_searchCancel.Token);
    }

    private async Task ResumeImagesAsync(CancellationToken ct)
    {
        try
        {
            await LoadCandidateImagesAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- 取り直し

    private bool NotCoolingDown => !IsCoolingDown;

    [RelayCommand(CanExecute = nameof(NotCoolingDown))]
    private void Refresh()
    {
        if (_editing?.Info.BoothId is not { } id) return;
        var card = Picked;
        StopFetch();
        Picked = card;
        IsFetching = true;
        _isItemPending = true;
        _fetchCancel = new CancellationTokenSource();
        _fetch = RefreshAsync(id, _fetchCancel.Token);
    }

    private async Task RefreshAsync(int id, CancellationToken ct)
    {
        _log.Info($"BOOTH refresh started. item={id}");
        BoothMessage = "BOOTHから最新の情報を取得しています…";
        try
        {
            var item = await _booth.FetchItemAsync(id, ct);
            var old = FindSaved(id);
            byte[]? image = null;
            Bitmap? preview = null;
            var failed = false;
            var cached = old?.ImageUrl == item.ImageUrl && _booth.FindImage(id) is { } path
                && await Task.Run(() =>
                {
                    using var saved = AssetItem.LoadImage(path);
                    return saved is not null;
                }, ct);
            if (item.ImageUrl is not null && !cached)
            {
                try
                {
                    image = await _booth.DownloadImageAsync(item.ImageUrl, ct);
                    if (image is not null) preview = await Task.Run(() => AssetItem.LoadImage(image), ct);
                    failed = preview is null;
                }
                catch (BoothException ex)
                {
                    _log.Warning($"BOOTH image refresh failed. item={id}", ex);
                    failed = true;
                }
            }
            ct.ThrowIfCancellationRequested();
            _isItemPending = false;
            _log.Info($"BOOTH refresh succeeded. item={id}");
            Compare(item, old, image, preview, failed);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BoothException or IOException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested) return;
            _log.Warning($"BOOTH refresh failed. item={id}", ex);
            BoothMessage = ex.Message;
        }
        finally
        {
            _ = CoolDownAsync();
            if (!ct.IsCancellationRequested) IsFetching = false;
        }
    }

    private async Task CoolDownAsync()
    {
        IsCoolingDown = true;
        await Task.Delay(TimeSpan.FromSeconds(3));
        IsCoolingDown = false;
    }

    private void Compare(BoothItem item, BoothItem? old, byte[]? image, Bitmap? bitmap, bool failed)
    {
        Changes.Clear();
        _beforeCompare = (_newItem, _newImage);
        // 画像を反映しなければ、次に取り直したときも違いとして出す
        _newItem = item with { ImageUrl = !failed && image is null ? item.ImageUrl : old?.ImageUrl };
        var same = new List<string>();

        Add("名前", Title.Trim(), item.Name, () => Title = item.Name);
        Add("ショップ", Shop.Trim(), item.Shop, () => Shop = item.Shop);
        if (BoothCategory.ToLibrary(item.Category) is { } category && Categories.Contains(category)) Add("カテゴリ", Category ?? "", category, () => Category = category);

        var tags = ToTags(item);
        if (SplitTags(Tags).ToHashSet().SetEquals(SplitTags(tags))) same.Add("タグ");
        else Changes.Add(new BoothChange("タグ", Tags.Trim(), tags, false, () => Tags = tags));

        if (!IsAvatar)
        {
            var found = FindNewAvatars(item);
            var current = Avatars.Where(a => a.IsChecked).Select(a => a.Name).ToList();
            if (found.Count == 0) same.Add("対応アバター");
            else Changes.Add(new BoothChange("対応アバター", string.Join("、", current), string.Join("、", current.Concat(found.Select(a => a.Name))), false, () => found.ForEach(a => a.IsChecked = true)));
        }

        if (image is not null && bitmap is not null)
        {
            Changes.Add(new BoothChange("画像", "", "", true, () =>
            {
                _newImage = image;
                _newItem = item;
                if (Picked is { } card) card.Image = bitmap;
            }) { CurrentImage = Picked?.Image, LatestImage = bitmap });
        }
        else if (!failed) same.Add("画像");

        SameNote = same.Count == 0 ? "" : $"変更のない項目: {string.Join("、", same)}";
        if (failed) SameNote = "画像を取得できませんでした。" + SameNote;
        IsComparing = Changes.Count > 0;
        BoothMessage = Changes.Count > 0 ? "" : failed ? "画像を取得できませんでした。その他の項目に変更はありません。" : "登録内容はBOOTHの最新情報と一致しています。";

        void Add(string name, string current, string latest, Action apply)
        {
            if (current == latest) same.Add(name);
            else Changes.Add(new BoothChange(name, current, latest, false, apply));
        }
    }

    /// <summary>選んだ項目を編集画面に入れる。登録は「保存する」を押したときに変わる。</summary>
    [RelayCommand]
    private void ApplyChanges()
    {
        var count = 0;
        foreach (var change in Changes.Where(c => c.IsChecked))
        {
            change.Apply();
            count++;
        }
        if (count == 0)
        {
            DiscardChanges();
            return;
        }
        CloseChanges();
        BoothMessage = $"{count}項目を反映しました！ 「保存する」を押すと確定します。";
    }

    /// <summary>反映せずに閉じる。保存しても、取り直した内容は書き込まない。</summary>
    [RelayCommand]
    private void DiscardChanges()
    {
        (_newItem, _newImage) = _beforeCompare;
        CloseChanges();
    }

    private void CloseChanges()
    {
        IsComparing = false;
        Changes.Clear();
    }

    private List<AvatarChoice> FindNewAvatars(BoothItem item)
    {
        var names = item.FindAvatars(Avatars.Where(a => !a.IsChecked).Select(a => a.Name), _names);
        return Avatars.Where(a => names.Contains(a.Name)).ToList();
    }

    private static string ToTags(BoothItem item) => string.Join(" ", item.Tags.Select(t => t.Replace(' ', '_').Replace('　', '_')));
    private static string[] SplitTags(string text) => text.Split([' ', '　', '、', ','], StringSplitOptions.RemoveEmptyEntries);

    // ---- 取得

    private async Task FetchAsync(int id, CancellationToken ct)
    {
        _log.Info($"BOOTH lookup started. item={id}");
        BoothMessage = "BOOTHから商品情報を取得しています…";
        try
        {
            await Task.Yield(); // 保存済みの情報は即座に返るため、入力欄の更新が終わるのを待つ
            var item = await _booth.GetItemAsync(id, ct);
            ct.ThrowIfCancellationRequested();
            _isItemPending = false;
            Fill(item);
            _log.Info($"BOOTH lookup succeeded. item={id} name=\"{item.Name}\"");
            BoothMessage = "";
            var card = Picked = new BoothCard(item.Id, item.Name, item.Shop, item.Category, item.ImageUrl);
            IsFetching = false;

            var image = await _booth.GetImageAsync(item, ct);
            ct.ThrowIfCancellationRequested();
            card.Image = image is null ? null : await Task.Run(() => AssetItem.LoadImage(image), ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BoothException or IOException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested) return;
            _log.Warning($"BOOTH lookup failed. item={id}", ex);
            IsFetching = false;
            IsAutoFailed = Picked is null; // 画像だけの失敗では、探し直さなくてよい
            BoothMessage = Picked is null ? $"{ex.Message} 手入力でも登録できます。" : "商品情報を取得しましたが、画像を読み込めませんでした。";
        }
    }

    private void Fill(BoothItem item)
    {
        ClearFilled();
        BoothId = item.Id.ToString();
        var (oldTitle, oldShop) = (Title, Shop);
        Title = item.Name;
        Shop = item.Shop;
        // 利用者が先に決めたものは変えない
        var (fillCategory, fillTags) = (Category is null, Tags.Trim().Length == 0);
        if (fillCategory && BoothCategory.ToLibrary(item.Category) is { } category && Categories.Contains(category)) Category = category;
        if (fillTags) Tags = ToTags(item);
        var avatars = FindNewAvatars(item);
        avatars.ForEach(a => a.IsChecked = true);
        _filled = new Filled(Title, Shop, fillCategory ? Category : null, fillTags ? Tags : null, avatars, oldTitle, oldShop);
        UpdateAvatarNote();
    }

    private void UpdateAvatarNote()
    {
        var (named, listed) = (_namedAvatars.Count, _filled?.Avatars.Count ?? 0);
        AvatarNote = (named, listed) switch
        {
            (0, 0) => "",
            (0, _) => $"商品ページから対応アバターを{listed}件選択しました！",
            (_, 0) => $"ファイル名から対応アバターを{named}件選択しました！",
            _ => $"ファイル名と商品ページから対応アバターを{named + listed}件選択しました！",
        };
    }

    /// <summary>自動で入力した項目を元に戻す。利用者が書き換えたものは残す。</summary>
    private void ClearFilled()
    {
        if (_filled is not { } filled) return;
        _filled = null;
        UpdateAvatarNote();
        if (Title == filled.Title) Title = filled.OldTitle;
        if (Shop == filled.Shop) Shop = filled.OldShop;
        if (Category == filled.Category) Category = null;
        if (Tags == filled.Tags) Tags = "";
        foreach (var avatar in filled.Avatars) avatar.IsChecked = false;
    }

    // ---- 登録するもの

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task PickFolder()
    {
        if (await _shell.PickFolderAsync("登録するフォルダを選ぶ") is { } path) SetPicked(path);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task PickFile()
    {
        if (await _shell.PickAssetFileAsync() is { } path) SetPicked(path);
    }

    // 選んでいる間に、右クリックメニューなどから別のものを受け取っていることがある
    private void SetPicked(string path)
    {
        if (HasSource) _addPending?.Invoke(path);
        else SetSource(path);
    }

    [RelayCommand] private void ClearPending() => _clearPending?.Invoke();

    /// <summary>登録するものを決め、名前から読み取れる項目を埋める。</summary>
    public void SetSource(string path)
    {
        if (!IsNew || IsBusy) return;
        SourcePath = Path.TrimEndingDirectorySeparator(path);
        Error = "";

        CanReference = !ArchiveExtractor.IsArchive(SourcePath) || Directory.Exists(SourcePath);
        if (!CanReference) (IsCopy, IsReference) = (true, false);

        StopSearch();
        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        (_isSearched, IsAutoFailed) = (false, false);
        StopFetch();
        ClearFilled();
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(SourcePath));
        var hint = FolderNameParser.Parse(name);
        Title = hint.SearchText.Length > 0 ? hint.SearchText : name;
        foreach (var avatar in _namedAvatars) avatar.IsChecked = false;
        var search = _names.Split(Title);
        _automaticSearch = search.Words;
        var avatars = search.Avatars;
        _namedAvatars = Avatars.Where(a => !a.IsChecked && avatars.Contains(a.Name)).ToList();
        _namedAvatars.ForEach(a => a.IsChecked = true);
        UpdateAvatarNote();
        BoothId = hint.IdCandidates.Count == 1 ? hint.IdCandidates[0].ToString() : "";
        IdCandidates.Clear();
        if (hint.IdCandidates.Count != 1)
            foreach (var id in hint.IdCandidates.Concat(hint.OptionalIds)) IdCandidates.Add(id);
        OnPropertyChanged(nameof(CanSearchInBrowser));

        if (!UseBooth) return;
        if (hint.IdCandidates.Count == 1) StartFetch(hint.IdCandidates[0]);
        else if (hint.IdCandidates.Count == 0 && hint.OptionalIds.Count == 0) StartSearch();
    }

    [RelayCommand]
    private void AddCategory()
    {
        var name = NewCategory.Trim();
        if (name.Length == 0) return;
        if (!Categories.Contains(name)) Categories.Add(name);
        Category = name;
        NewCategory = "";
    }

    [RelayCommand]
    private void AddAvatar()
    {
        var name = NewAvatar.Trim();
        if (name.Length == 0) return;
        if (Avatars.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) is { } existing) existing.IsChecked = true;
        else Avatars.Add(new AvatarChoice(name, true));
        NewAvatar = "";
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        // 「追加」を押し忘れた入力も反映する
        if (!IsMerging) AddCategory();
        if (ShowAvatars) AddAvatar();
        int? boothId = null;
        if ((IsMerging ? ValidateAvatars() : Validate(out boothId)) is { } problem)
        {
            Error = problem;
            return;
        }

        var tags = SplitTags(Tags).Distinct().ToList();
        var avatars = Avatars.Where(a => a.IsChecked).Select(a => a.Name).ToList();
        var info = IsMerging ? MergeTarget!.Info : new AssetInfo
        {
            Title = Title.Trim(),
            Shop = Shop.Trim(),
            Category = Category!,
            BoothId = boothId,
            Memo = Memo.Trim(),
            Tags = tags,
            Avatars = IsAvatar ? [] : avatars,
            AvatarName = IsAvatar ? AvatarName.Trim() : null,
        };

        // 商品情報の取得中なら待たず、いま画面にある内容で登録する
        if (_isItemPending) StopFetch();
        var wasSearching = _isSearching;
        StopSearch();

        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Error = "";
        try
        {
            if (_editing is not null)
            {
                _library.Store.Update(_editing.Id, info);
                var refreshed = await SaveRefreshedAsync(cts.Token);
                await WaitImageAsync(cts.Token);
                _log.Info($"Asset updated. title=\"{info.Title}\"");
                _closed(_editing.Id, refreshed ? "保存しました！" : "保存しましたが、BOOTHの商品情報と画像は更新できませんでした。");
                return;
            }

            Progress = "取り込んでいます…";
            var progress = new Progress<string>(f => Progress = $"取り込んでいます… {f}");
            if (IsMerging)
            {
                var target = MergeTarget!;
                var result = await _library.MergeAsync(target, SourcePath, avatars, tags, AskOverwriteAsync, progress, cts.Token);
                _log.Info($"Files added to the asset. title=\"{info.Title}\" added={result.Added} overwritten={result.Overwritten} skipped={result.Skipped} same={result.Same}");
                if (result.Warnings.Count > 0) _log.Warning($"Some files were not imported as is. title=\"{info.Title}\" count={result.Warnings.Count}");
                await WaitImageAsync(cts.Token);
                _closed(target.Id, ToMessage(info.Title, result));
                return;
            }

            var mode = IsCopy ? StorageMode.Copy : StorageMode.Reference;
            var (asset, warnings) = await _library.RegisterAsync(SourcePath, mode, info, progress, cts.Token);
            _log.Info($"Asset registered. title=\"{info.Title}\" storage={mode}");
            if (warnings.Count > 0) _log.Warning($"Some files were not imported as is. title=\"{info.Title}\" count={warnings.Count}");
            await WaitImageAsync(cts.Token);
            _closed(asset.Id, warnings.Count == 0 ? "登録しました！" : $"登録しました。以下の点をご確認ください。\n{string.Join("\n", warnings)}");
        }
        catch (OperationCanceledException)
        {
            ShowStoppedSearch(wasSearching);
            _log.Info("Registration canceled.");
            Error = "キャンセルしました。";
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
            ShowStoppedSearch(wasSearching);
            _log.Error($"Failed to save the asset. title=\"{info.Title}\"", ex);
            Error = ex.Message;
        }
        finally
        {
            _running = null;
            IsBusy = false;
            Progress = "";
        }
    }

    private static string ToMessage(string title, MergeResult result)
    {
        var notes = new List<string>();
        if (result.Overwritten > 0) notes.Add($"同名のunitypackageを{result.Overwritten}件上書きしました。");
        if (result.Skipped > 0) notes.Add($"「上書きしない」を選んだため、同名のunitypackage（{result.Skipped}件）は追加しませんでした。");
        if (result.Same > 0) notes.Add($"名前と内容が同じunitypackage（{result.Same}件）は重複するため、追加しませんでした。");
        return string.Join("\n", [$"「{title}」にファイルを{result.Added}件追加しました！", .. notes, .. result.Warnings]);
    }

    private async Task<bool> AskOverwriteAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        _overwriteAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        OverwriteFiles = files;
        IsAskingOverwrite = true;
        try
        {
            return await _overwriteAnswer.Task.WaitAsync(ct);
        }
        finally
        {
            IsAskingOverwrite = false;
            _overwriteAnswer = null;
        }
    }

    [RelayCommand] private void AnswerOverwrite(bool yes) => _overwriteAnswer?.TrySetResult(yes);

    /// <summary>取り直した内容を保存する。登録は済んでいるので、失敗しても続ける。</summary>
    /// <returns>書き込めたか、書き込むものがなければtrue。</returns>
    private async Task<bool> SaveRefreshedAsync(CancellationToken ct)
    {
        if (_newItem is not { } item) return true;
        try
        {
            if (_newImage is { } image) await _booth.SaveImageAsync(item.Id, image, ct);
            await _booth.SaveItemAsync(item, ct);
            return true;
        }
        catch (Exception ex) when (ex is BoothException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _log.Warning($"Failed to save the refreshed BOOTH item. item={item.Id}", ex);
            return false;
        }
    }

    /// <summary>一覧に画像を出すため、取得中の画像を待つ。登録は済んでいるので、中止や失敗でも続ける。</summary>
    private async Task WaitImageAsync(CancellationToken ct)
    {
        if (!_fetch.IsCompleted) Progress = "画像を取得しています…";
        try
        {
            await _fetch.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            _fetchCancel?.Cancel();
        }
        catch (Exception ex)
        {
            _log.Warning("Image fetch failed after registration.", ex);
        }
    }

    private const string ReservedName = $"「{LibraryStore.All}」はカテゴリとアバターの名前に使えません。別の名前を入力してください。";

    private string? ValidateAvatars() => Avatars.Any(a => a.IsChecked && a.Name == LibraryStore.All) ? ReservedName : null;

    private string? Validate(out int? boothId)
    {
        boothId = null;
        if (Title.Trim().Length == 0) return "名前を入力してください。";
        if (Category is null) return "カテゴリを選んでください。";
        if (Category == LibraryStore.All || (IsAvatar && AvatarName.Trim() == LibraryStore.All)) return ReservedName;
        if (!IsAvatar && ValidateAvatars() is { } problem) return problem;
        if (IsAvatar && AvatarName.Trim().Length == 0) return "対応アバターの一覧に表示する名前を入力してください。";
        if (BoothId.Trim().Length == 0) return null;
        if (BoothLink.ParseId(BoothId) is not { } id) return "BOOTHの商品ページのURLか、商品ID（数字）を入力してください。";
        boothId = id;
        return null;
    }

    /// <summary>取り込み中なら中止し、そうでなければ閉じる。</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else if (IsComparing) DiscardChanges();
        else
        {
            StopSearch();
            StopFetch();
            _closed(null, "");
        }
    }
}
