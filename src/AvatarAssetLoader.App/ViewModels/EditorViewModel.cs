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

/// <summary>アセットの新規登録と編集。</summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly BoothClient _booth;
    private readonly string _boothSettingsPath;
    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly Asset? _editing;
    private readonly IReadOnlyList<Asset> _existing;
    private readonly Action<Guid?, string> _closed;
    private CancellationTokenSource? _running;

    // BOOTHからの取得。商品情報の後に画像を取得する
    private CancellationTokenSource? _fetchCancel;
    private Task _fetch = Task.CompletedTask;
    private int? _fetchId;
    private bool _isItemPending;
    private (string Shop, string? Category, string? Tags)? _filled; // 自動入力しなかった項目はnull

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _sourcePath = "";

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _shop = "";
    [ObservableProperty] private string _boothId = "";
    [ObservableProperty] private string _boothMessage = "";
    [ObservableProperty] private Bitmap? _boothImage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FetchCommand))]
    private bool _useBooth;

    [ObservableProperty] private string? _category;
    [ObservableProperty] private string _newCategory = "";
    [ObservableProperty] private string _avatarName = "";
    [ObservableProperty] private string _newAvatar = "";
    [ObservableProperty] private string _tags = "";
    [ObservableProperty] private string _memo = "";
    [ObservableProperty] private bool _isCopy = true;
    [ObservableProperty] private bool _isReference;
    [ObservableProperty] private bool _canReference = true;
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _progress = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(PickFolderCommand), nameof(PickFileCommand))]
    private bool _isBusy;

    /// <param name="closed">閉じるときに呼ぶ。保存した場合はアセットのIDと、利用者に伝える文を渡す。</param>
    public EditorViewModel(AssetLibrary library, BoothClient booth, string boothSettingsPath, IShell shell, AppLog log, Asset? editing, Action<Guid?, string> closed)
    {
        (_library, _shell, _log, _editing, _closed) = (library, shell, log, editing, closed);
        (_booth, _boothSettingsPath) = (booth, boothSettingsPath);
        _useBooth = BoothSettings.Load(boothSettingsPath).Enabled;
        _existing = library.Store.GetAssets();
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
        if (info.BoothId is { } id && booth.FindImage(id) is { } image) BoothImage = AssetItem.LoadImage(image);
    }

    public ObservableCollection<string> Categories { get; }
    public ObservableCollection<AvatarChoice> Avatars { get; }

    /// <summary>フォルダ名に複数あった商品IDの候補。</summary>
    public ObservableCollection<int> IdCandidates { get; } = [];

    public bool IsNew => _editing is null;
    public string Heading => IsNew ? "アセットを登録" : "アセットを編集";
    public string SaveLabel => IsNew ? "登録する" : "保存する";
    public bool HasSource => SourcePath.Length > 0;
    public bool IsAvatar => Category == LibraryStore.AvatarCategory;

    private bool NotBusy => !IsBusy;
    private bool CanSave => !IsBusy && (HasSource || !IsNew);

    partial void OnCategoryChanged(string? value) => OnPropertyChanged(nameof(IsAvatar));

    partial void OnBoothIdChanged(string value)
    {
        var id = BoothLink.ParseId(value);
        var same = id is null ? null : _existing.FirstOrDefault(a => a.Info.BoothId == id && a.Id != _editing?.Id);
        Notice = same is null ? "" : $"同じ商品IDの「{same.Info.Title}」が登録済みです。";
        FetchCommand.NotifyCanExecuteChanged();

        if (id is not null && id == _fetchId) return;
        StopFetch();
        // 商品ページのURLを貼り付けたときは、そのまま取得する。IDの手入力は途中の可能性があるため、ボタンを待つ
        if (id is not null && UseBooth && value.Contains('/')) StartFetch(id.Value);
    }

    partial void OnUseBoothChanged(bool value)
    {
        if (!value) StopFetch();
        try
        {
            var settings = BoothSettings.Load(_boothSettingsPath);
            settings.Enabled = value;
            settings.Save(_boothSettingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning("Failed to save the BOOTH setting.", ex);
            Error = $"設定を保存できませんでした。{ex.Message}";
        }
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
        var words = Title.Trim();
        if (words.Length == 0) BoothMessage = "検索する名前を入力してください。";
        else if (await _shell.OpenUrlAsync(BoothLink.SearchPage(words))) BoothMessage = "検索結果をブラウザで開きました。商品ページのURLを、商品IDの欄に貼り付けてください。BOOTHの商品でなければ、空欄のまま登録できます。";
        else
        {
            _log.Warning("Failed to open the browser.");
            BoothMessage = "ブラウザを開けませんでした。BOOTHで商品を探し、商品ページのURLを貼り付けてください。";
        }
    }

    private void StartFetch(int id)
    {
        StopFetch();
        _fetchId = id;
        _isItemPending = true;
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
        BoothImage = null;
    }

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
            BoothMessage = $"BOOTHの「{item.Name}」の情報を入力しました。違う商品なら、商品IDを直してください。";

            var image = await _booth.GetImageAsync(item, ct);
            ct.ThrowIfCancellationRequested();
            BoothImage = image is null ? null : AssetItem.LoadImage(image);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BoothException or IOException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested) return;
            _log.Warning($"BOOTH lookup failed. item={id}", ex);
            BoothMessage = $"{ex.Message} このまま手入力で登録できます。";
        }
    }

    private void Fill(BoothItem item)
    {
        ClearFilled();
        BoothId = item.Id.ToString();
        Title = item.Name;
        Shop = item.Shop;
        // 利用者が先に決めたものは変えない
        var (fillCategory, fillTags) = (Category is null, Tags.Trim().Length == 0);
        if (fillCategory && BoothCategory.ToLibrary(item.Category) is { } category && Categories.Contains(category)) Category = category;
        if (fillTags) Tags = string.Join(" ", item.Tags.Select(t => t.Replace(' ', '_').Replace('　', '_')));
        _filled = (Shop, fillCategory ? Category : null, fillTags ? Tags : null);
    }

    /// <summary>別の商品に変えるとき、前の商品から入力した項目を消す。利用者が書き換えたものは残す。</summary>
    private void ClearFilled()
    {
        if (_filled is not { } filled) return;
        _filled = null;
        if (Shop == filled.Shop) Shop = "";
        if (Category == filled.Category) Category = null;
        if (Tags == filled.Tags) Tags = "";
    }

    // ---- 登録するもの

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task PickFolder()
    {
        if (await _shell.PickFolderAsync("登録するフォルダを選ぶ") is { } path) SetSource(path);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task PickFile()
    {
        if (await _shell.PickAssetFileAsync() is { } path) SetSource(path);
    }

    /// <summary>登録するものを決め、名前から読み取れる項目を埋める。</summary>
    public void SetSource(string path)
    {
        if (!IsNew || IsBusy) return;
        SourcePath = Path.TrimEndingDirectorySeparator(path);
        Error = "";

        CanReference = !ArchiveExtractor.IsArchive(SourcePath) || Directory.Exists(SourcePath);
        if (!CanReference) (IsCopy, IsReference) = (true, false);

        ClearFilled();
        var name = Path.GetFileName(SourcePath);
        var hint = FolderNameParser.Parse(name);
        Title = hint.SearchText.Length > 0 ? hint.SearchText : name;
        BoothId = hint.IdCandidates.Count == 1 ? hint.IdCandidates[0].ToString() : "";
        IdCandidates.Clear();
        if (hint.IdCandidates.Count > 1) foreach (var id in hint.IdCandidates) IdCandidates.Add(id);

        if (!UseBooth) return;
        if (hint.IdCandidates.Count == 1) StartFetch(hint.IdCandidates[0]);
        else if (hint.IdCandidates.Count == 0) _ = SearchBooth();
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
        AddCategory();
        if (!IsAvatar) AddAvatar();
        if (Validate(out var boothId) is { } problem)
        {
            Error = problem;
            return;
        }

        var info = new AssetInfo
        {
            Title = Title.Trim(),
            Shop = Shop.Trim(),
            Category = Category!,
            BoothId = boothId,
            Memo = Memo.Trim(),
            Tags = Tags.Split([' ', '　', '、', ','], StringSplitOptions.RemoveEmptyEntries).Distinct().ToList(),
            Avatars = IsAvatar ? [] : Avatars.Where(a => a.IsChecked).Select(a => a.Name).ToList(),
            AvatarName = IsAvatar ? AvatarName.Trim() : null,
        };

        // 商品情報の取得中なら待たず、いま画面にある内容で登録する
        if (_isItemPending) StopFetch();

        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Error = "";
        try
        {
            _library.Store.AddCategory(info.Category);
            if (_editing is not null)
            {
                _library.Store.Update(_editing.Id, info);
                await WaitImageAsync(cts.Token);
                _log.Info($"Asset updated. title=\"{info.Title}\"");
                _closed(_editing.Id, "保存しました。");
                return;
            }

            Progress = "取り込んでいます…";
            var mode = IsCopy ? StorageMode.Copy : StorageMode.Reference;
            var (asset, warnings) = await _library.RegisterAsync(SourcePath, mode, info, new Progress<string>(f => Progress = $"取り込んでいます… {f}"), cts.Token);
            _log.Info($"Asset registered. title=\"{info.Title}\" storage={mode}");
            if (warnings.Count > 0) _log.Warning($"Some archives were not extracted. title=\"{info.Title}\" count={warnings.Count}");
            await WaitImageAsync(cts.Token);
            _closed(asset.Id, warnings.Count == 0 ? "登録しました。" : $"登録しました。一部は圧縮ファイルのままです: {string.Join(" ", warnings)}");
        }
        catch (OperationCanceledException)
        {
            _log.Info("Registration canceled.");
            Error = "取り消しました。";
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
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
    }

    private string? Validate(out int? boothId)
    {
        boothId = null;
        if (Title.Trim().Length == 0) return "名前を入力してください。";
        if (Category is null) return "カテゴリを選んでください。";
        if (IsAvatar && AvatarName.Trim().Length == 0) return "アバター名を入力してください。衣装などの対応アバターを選ぶときに使います。";
        if (BoothId.Trim().Length == 0) return null;
        if (BoothLink.ParseId(BoothId) is not { } id) return "BOOTHの商品ID（数字）か、商品ページのURLを入力してください。";
        boothId = id;
        return null;
    }

    /// <summary>取り込み中なら中止し、そうでなければ閉じる。</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else
        {
            StopFetch();
            _closed(null, "");
        }
    }
}
