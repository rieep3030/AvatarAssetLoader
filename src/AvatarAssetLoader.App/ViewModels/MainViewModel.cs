using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public const string All = LibraryStore.All;
    private const int MaxFilesShown = 200;

    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly AssetLibrary _library;
    private readonly BoothClient _booth;
    private readonly string _boothSettingsPath;
    private readonly string _dataFolder;
    private readonly Queue<string> _pending = new();
    private List<AssetItem> _assets = [];
    private readonly bool _hadData;
    private bool _reloading;
    private bool _filtering;
    private AssetItem? _filesOf; // 右の欄にファイルを出しているアセット

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private CategoryItem? _selectedCategory;
    [ObservableProperty] private object? _selectedNode; // 左の欄で選んでいる、カテゴリかアセットか、ピン止めしたアセット
    [ObservableProperty] private string? _selectedAvatar = All;
    [ObservableProperty] private EditorViewModel? _editor;
    [ObservableProperty] private ManageViewModel? _manage;
    [ObservableProperty] private CompatibleViewModel? _compatible;
    [ObservableProperty] private StorageViewModel? _storage;

    [ObservableProperty] private ResetViewModel? _reset;
    [ObservableProperty] private SettingsViewModel? _settings;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isMissing;
    [ObservableProperty] private string _filesNote = "";

    [ObservableProperty] private AssetItem? _deleteTarget;

    [ObservableProperty] private AssetItem? _selectedAsset;

    /// <summary>処理の途中でウィンドウを閉じようとしたときの確認。確認していなければ空。</summary>
    [ObservableProperty] private string _exitQuestion = "";
    private bool _isExiting;

    public MainViewModel(IShell shell, string dataFolder, AppLog log)
    {
        (_shell, _log, _dataFolder) = (shell, log, dataFolder);
        _hadData = File.Exists(Path.Combine(dataFolder, "library.db"));
        _library = new AssetLibrary(dataFolder);
        _boothSettingsPath = Path.Combine(dataFolder, "booth.json");
        _booth = new BoothClient(Path.Combine(dataFolder, "booth"), shrink: image => AssetItem.ShrinkImage(image, BoothSettings.Load(_boothSettingsPath).CompressImages));
        Import = new ImportViewModel(shell, dataFolder, log);
        Theme = new ThemeViewModel(Path.Combine(dataFolder, "appearance.json"));
        Import.Queue.CollectionChanged += (_, _) => UpdateQueued();
        Update = new UpdateViewModel(new Updater(Path.Combine(dataFolder, "updates"), Updater.ReadBaseId(AppContext.BaseDirectory)), Path.Combine(dataFolder, "update.json"), App.Version,
            Updater.IsInstalled(AppContext.BaseDirectory), shell, log, () => HasDialog || Import.IsBusy || _pending.Count > 0, () => Settings is not null);
        PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Editor) or nameof(Manage) or nameof(Compatible) or nameof(Storage) or nameof(Reset) or nameof(Settings) or nameof(DeleteTarget) or nameof(ExitQuestion)) Update.ShowWaiting(); };
        Import.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Import.IsOpen) or nameof(Import.IsBusy)) Update.ShowWaiting(); };
        // 終了の確認を出している間に処理が終わったら、説明を今の状態に合わせる
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(Editor) or nameof(Compatible) or nameof(Storage))) return;
            if ((e.PropertyName == nameof(Editor) ? (INotifyPropertyChanged?)Editor : e.PropertyName == nameof(Compatible) ? Compatible : Storage) is { } opened) opened.PropertyChanged += RefreshExitQuestion;
            UpdateExitQuestion();
        };
        Import.PropertyChanged += RefreshExitQuestion;
        Reload(null);
        _ = ShrinkImagesAsync();
    }

    private async Task ShrinkImagesAsync()
    {
        try
        {
            if (!BoothSettings.Load(_boothSettingsPath).CompressImages) return;
            var count = await Task.Run(() => _booth.ShrinkSavedImagesAsync(AssetItem.IsShrunk));
            if (count > 0) _log.Info($"Saved images compressed. count={count}");
        }
        catch (Exception ex)
        {
            _log.Warning("Failed to compress saved images.", ex); // 元の画像のまま使える
        }
    }

    public ImportViewModel Import { get; }
    public ThemeViewModel Theme { get; }
    public UpdateViewModel Update { get; }

    /// <summary>左の欄に並べるもの。「すべて」、ピン止めしたアセット、カテゴリの順。</summary>
    public ObservableCollection<ITopNode> Nodes { get; } = [];
    public IEnumerable<CategoryItem> Categories => Nodes.OfType<CategoryItem>();
    public ObservableCollection<AvatarItem> AvatarFilters { get; } = [];
    public ObservableCollection<AssetItem> VisibleAssets { get; } = [];
    public ObservableCollection<FileItem> Files { get; } = [];

    public bool IsLibraryEmpty => _assets.Count == 0;
    public bool IsNoMatch => _assets.Count > 0 && VisibleAssets.Count == 0;
    public string DeleteExplanation => DeleteTarget?.Asset.Storage == StorageMode.Reference
        ? "アセットの登録だけを削除します。参照先のファイルは残ります。"
        : DeleteTarget is { } target && !_library.Files.Exists(target.Asset)
        ? "このアセットのファイルが見つかりません。外付けドライブなどに保存している場合は、接続されているか確認してください。このまま削除すると、登録情報だけが削除されます。この操作は元に戻せません。"
        : "アセットの登録と管理フォルダ内のコピーを削除します。元のファイルは残ります。この操作は元に戻せません。";

    // 閉じるときは知らせない。フェードの途中で文が変わるため
    partial void OnDeleteTargetChanged(AssetItem? value) { if (value is not null) OnPropertyChanged(nameof(DeleteExplanation)); }

    private bool HasDialog => Editor is not null || Manage is not null || Compatible is not null || Storage is not null || Reset is not null || DeleteTarget is not null || Import.IsOpen || ExitQuestion.Length > 0 || _isExiting;

    /// <summary>画面が出た後に呼ぶ。</summary>
    public Task StartUpdateAsync() => Update.StartAsync(_hadData);

    public void Dispose()
    {
        Update.Dispose();
        _booth.Dispose();
        _library.Dispose();
    }

    // ---- 一覧

    private void Reload(Guid? select, string? newCategory = null, string? newAvatar = null, string? expand = null)
    {
        // 読み取りに失敗しても今の一覧を使い続けられるよう、先にすべて読む
        var categories = _library.Store.GetCategoryDetails();
        var avatars = _library.Store.GetAvatars();
        var colors = categories.ToDictionary(c => c.Name, c => c.Color);
        _assets = _library.Store.GetAssets().Select(a => new AssetItem(a, colors.GetValueOrDefault(a.Info.Category))
        {
            ImagePath = a.Info.BoothId is { } id ? _booth.FindImage(id) : null
        }).ToList();

        // 選択を外しているときは、読み直しても外したままにする
        var isDeselected = select is null && SelectedAsset is null && VisibleAssets.Count > 0;
        _reloading = true;
        var category = newCategory ?? SelectedCategory?.Name;
        var avatar = newAvatar ?? SelectedAvatar;
        var node = (SelectedNode as AssetItem)?.Asset.Id;
        var pinned = (SelectedNode as PinnedAsset)?.Asset.Asset.Id;
        var expanded = Categories.Where(c => c.IsExpanded).Select(c => c.Name).ToHashSet();
        if (expand is not null) expanded.Add(expand);

        Nodes.Clear();
        Nodes.Add(new CategoryItem(All, _assets.Count));
        foreach (var a in _assets.Where(a => a.IsPinned).OrderBy(a => a.Asset.PinOrder).ThenBy(a => a.Info.Title, StringComparer.CurrentCulture)) Nodes.Add(new PinnedAsset(a));
        foreach (var c in categories)
        {
            var assets = _assets.Where(a => a.Info.Category == c.Name).OrderBy(a => a.Info.Title, StringComparer.CurrentCulture).ToList();
            Nodes.Add(new CategoryItem(c.Name, assets.Count, c.IsPinned, assets) { IsExpanded = expanded.Contains(c.Name) });
        }
        SelectedCategory = Categories.FirstOrDefault(c => c.Name == category) ?? Categories.First();
        SelectedNode = SelectedCategory;

        AvatarFilters.Clear();
        AvatarFilters.Add(new AvatarItem(All));
        foreach (var a in avatars) AvatarFilters.Add(new AvatarItem(a.Name, a.IsPinned));
        UpdateGroups();
        SelectedAvatar = null; // 同じ名前を入れ直すだけでは画面に伝わらず、作り直した一覧で選択の色が消える
        SelectedAvatar = AvatarFilters.FirstOrDefault(a => a.Name == avatar)?.Name ?? All;

        _reloading = false;
        Filter(select ?? SelectedAsset?.Asset.Id, isDeselected);
        if (node is not null && SelectedAsset?.Asset.Id == node && SelectedAsset.Info.Category == SelectedCategory.Name) SelectedNode = SelectedAsset;
        if (pinned is not null && SelectedAsset?.Asset.Id == pinned && SelectedCategory.Name == All && Nodes.OfType<PinnedAsset>().FirstOrDefault(p => p.Asset == SelectedAsset) is { } row) SelectedNode = row;
    }

    // 「すべて」、ピン止めしたもの、残りの境目に横線を引く
    private void UpdateGroups()
    {
        for (var i = 1; i < Nodes.Count; i++) Nodes[i].StartsGroup = i == 1 || IsPinned(Nodes[i]) != IsPinned(Nodes[i - 1]);
        for (var i = 1; i < AvatarFilters.Count; i++) AvatarFilters[i].StartsGroup = i == 1 || AvatarFilters[i].IsPinned != AvatarFilters[i - 1].IsPinned;

        static bool IsPinned(ITopNode node) => node is PinnedAsset or CategoryItem { IsPinned: true };
    }

    partial void OnSearchTextChanged(string value) => Filter(SelectedAsset?.Asset.Id);
    partial void OnSelectedCategoryChanged(CategoryItem? value) => Filter(SelectedAsset?.Asset.Id);
    partial void OnSelectedAvatarChanged(string? value) => Filter(SelectedAsset?.Asset.Id);

    partial void OnSelectedNodeChanged(object? value)
    {
        if (_reloading) return;
        if (value is CategoryItem category) SelectedCategory = category;
        else if (value is PinnedAsset pinned && (pinned.Asset != SelectedAsset || SelectedCategory?.Name != All)) Show(pinned.Asset, All);
        else if (value is AssetItem asset && (asset != SelectedAsset || SelectedCategory?.Name != asset.Info.Category)) Show(asset, asset.Info.Category);
    }

    /// <summary>左の欄で選んだアセットや、保存したアセットを、一覧でも選ぶ。検索や対応アバターの条件で隠れていれば、条件を外す。</summary>
    /// <param name="categoryName">一覧に出すカテゴリ。ピン止めした行からは「すべて」にする。</param>
    private void Show(AssetItem asset, string categoryName)
    {
        _reloading = true;
        var category = Categories.First(c => c.Name == categoryName);
        // 保存でカテゴリが切り替わるときは、左の欄に前の選択が残っている
        if (category != SelectedCategory && (SelectedNode as AssetItem ?? (SelectedNode as PinnedAsset)?.Asset) != asset) SelectedNode = category;
        SelectedCategory = category;
        if (!IsMatch(asset))
        {
            SearchText = "";
            SelectedAvatar = All;
        }
        _reloading = false;
        Filter(asset.Asset.Id);
    }

    /// <summary>カテゴリと対応アバターの両方を「すべて」にする。検索語は変えない。</summary>
    public void ShowAll()
    {
        SelectedNode = Categories.First();
        SelectedAvatar = All;
    }

    /// <summary>検索語と対応アバターの条件に合うか。</summary>
    private bool IsMatch(AssetItem asset) =>
        (SelectedAvatar is not { } a || a == All || asset.IsFor(a)) && asset.Matches(SearchText.Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries));

    private bool IsSelectedAvatar(AssetItem asset) => SelectedAvatar is { } a && a != All && string.Equals(asset.Info.AvatarName, a, StringComparison.OrdinalIgnoreCase);

    /// <summary>一覧の並び順。「added」「title」「shop」に、「-asc」か「-desc」を付ける。</summary>
    public string Sort
    {
        get => Theme.Sort;
        set
        {
            if (value == Theme.Sort) return;
            Theme.Sort = value;
            Filter(SelectedAsset?.Asset.Id, keepDeselected: SelectedAsset is null);
        }
    }

    // 元の並びは追加日の新しい順。ショップ名が空のものは、どちらの向きでも最後に置く
    private IEnumerable<AssetItem> Sorted() => Sort switch
    {
        "added-asc" => Enumerable.Reverse(_assets),
        "title-asc" => _assets.OrderBy(a => a.Info.Title, StringComparer.CurrentCulture),
        "title-desc" => _assets.OrderByDescending(a => a.Info.Title, StringComparer.CurrentCulture),
        "shop-asc" => _assets.OrderBy(a => !a.HasShop).ThenBy(a => a.Info.Shop, StringComparer.CurrentCulture).ThenBy(a => a.Info.Title, StringComparer.CurrentCulture),
        "shop-desc" => _assets.OrderBy(a => !a.HasShop).ThenByDescending(a => a.Info.Shop, StringComparer.CurrentCulture).ThenBy(a => a.Info.Title, StringComparer.CurrentCulture),
        _ => _assets,
    };

    private void Filter(Guid? select, bool keepDeselected = false)
    {
        if (_reloading) return;
        _filtering = true;
        var visible = Sorted().Where(a => (SelectedCategory is not { } c || c.Name == All || a.Info.Category == c.Name) && IsMatch(a))
            .OrderByDescending(IsSelectedAvatar).ToList(); // 選んだ対応アバターの本体は、並び順に関係なく先頭に置く
        // 同じ結果なら入れ直さない。検索の1文字ごとに一覧を作り直すと、件数が多いときに入力が遅れる
        if (!visible.SequenceEqual(VisibleAssets))
        {
            VisibleAssets.Clear();
            foreach (var asset in visible) VisibleAssets.Add(asset);
        }
        SelectedAsset = visible.FirstOrDefault(a => a.Asset.Id == select) ?? (keepDeselected ? null : visible.FirstOrDefault());
        _filtering = false;
        ShowFiles();
        FollowSelection();
        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(IsNoMatch));
    }

    // ---- ファイル

    partial void OnSelectedAssetChanged(AssetItem? value)
    {
        FollowSelection();
        if (!_filtering) ShowFiles(); // 絞り込みの途中では、選択が一度外れて戻る
    }

    // 選んでいるものが変わったときだけ読む。一覧を読み直すと別のものになるため、番号ではなく中身そのもので比べる
    private void ShowFiles()
    {
        if (_filesOf == SelectedAsset) return;
        _filesOf = SelectedAsset;
        _ = LoadFilesAsync(SelectedAsset);
    }

    /// <summary>左の欄でアセットを選んでいるときに、一覧で選んだものへ合わせる。</summary>
    private void FollowSelection()
    {
        if (!_filtering && SelectedNode is AssetItem node && node != SelectedAsset) SelectedNode = (object?)SelectedAsset ?? SelectedCategory;
        // カテゴリは閉じていることがあるため、一覧で別のものを選んだときは、カテゴリの行へ戻す
        if (!_filtering && SelectedNode is PinnedAsset pinned && pinned.Asset != SelectedAsset) SelectedNode = SelectedCategory;
    }

    private async Task LoadFilesAsync(AssetItem? item)
    {
        Files.Clear();
        FilesNote = "";
        IsMissing = false;
        if (item is null) return;

        IReadOnlyList<AssetFile> files;
        try
        {
            files = await _library.Files.ListAsync(item.Asset);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Failed to list the files. title=\"{item.Info.Title}\"", ex);
            if (SelectedAsset != item) return;
            IsMissing = true;
            FilesNote = item.IsReference
                ? $"元の場所にファイルが見つかりませんでした。\n{item.Asset.ReferencePath}"
                : "管理フォルダにファイルが見つかりませんでした。";
            return;
        }

        if (SelectedAsset != item) return; // 読んでいる間に別のアセットが選ばれた
        Files.Clear();
        foreach (var file in files.Where(f => f.IsPackage).Take(MaxFilesShown)) Files.Add(new FileItem(file));
        FilesNote = (Files.Count, files.Count - Files.Count) switch
        {
            (0, 0) => "ファイルがありません。",
            (0, var rest) => $".unitypackageファイルはありません。その他のファイル（{rest}件）は「フォルダを開く」で確認できます。",
            (_, 0) => "",
            (_, var rest) => $"その他のファイル（{rest}件）は「フォルダを開く」で確認できます。",
        };
        UpdateQueued();
    }

    private void UpdateQueued()
    {
        foreach (var file in Files) file.IsQueued = Import.Queue.Any(q => string.Equals(q.FilePath, file.File.FullPath, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private async Task AddToImport(FileItem file)
    {
        Status = "";
        await Import.AddPathsAsync([file.File.FullPath]);
        if (!file.IsQueued) await Import.OpenCommand.ExecuteAsync(null); // 追加できなかった理由を見せる
    }

    [RelayCommand]
    private async Task OpenFolder(AssetItem? target)
    {
        if ((target ?? SelectedAsset) is not { } item) return;
        var root = _library.Files.GetRoot(item.Asset);
        if (await _shell.OpenFolderAsync(File.Exists(root) ? Path.GetDirectoryName(root)! : root)) return;
        _log.Warning($"Failed to open the folder. path=\"{root}\"");
        Status = "フォルダを開けませんでした。";
    }

    [RelayCommand]
    private async Task OpenBoothPage(AssetItem? target)
    {
        if ((target ?? SelectedAsset)?.Info.BoothId is not { } id || await _shell.OpenUrlAsync(BoothLink.ItemPage(id))) return;
        _log.Warning("Failed to open the browser.");
        Status = "ブラウザを開けませんでした。";
    }

    /// <summary>アセットのファイルかフォルダがあり、「フォルダを開く」を使えるか。</summary>
    public bool HasFiles(AssetItem item) => _library.Files.Exists(item.Asset);

    [RelayCommand]
    private async Task RelocateToFolder()
    {
        if (SelectedAsset is { IsReference: true } item) SetLocation(item, await _shell.PickFolderAsync($"「{item.Info.Title}」の新しい参照先を選んでください"));
    }

    [RelayCommand]
    private async Task RelocateToFile()
    {
        if (SelectedAsset is { IsReference: true } item) SetLocation(item, await _shell.PickAssetFileAsync());
    }

    private void SetLocation(AssetItem item, string? path)
    {
        if (path is null) return;
        if (File.Exists(path) && ArchiveExtractor.IsArchive(path))
        {
            _log.Warning($"An archive cannot be referenced. path=\"{path}\"");
            Status = "圧縮ファイルは参照先に指定できません。展開したフォルダを選んでください。";
            return;
        }
        Run(() =>
        {
            _library.SetReferencePath(item.Asset.Id, path);
            _log.Info($"Reference path changed. title=\"{item.Info.Title}\" path=\"{path}\"");
            ReloadAndReport("参照先を変更しました！", () => Reload(item.Asset.Id));
        });
    }

    // ---- カテゴリと対応アバターの整理

    /// <summary>右クリックで改名・削除できる項目か。「アバター」カテゴリは対応アバターの仕組みと結び付いているため除く。</summary>
    public static bool CanManage(object? item) => item switch
    {
        CategoryItem c => c.Name is not (All or LibraryStore.AvatarCategory),
        AvatarItem a => a.Name != All,
        _ => false,
    };

    public void OpenManage(object item, bool isDelete)
    {
        if (!CanManage(item)) return;
        Status = "";
        var name = (item as CategoryItem)?.Name ?? ((AvatarItem)item).Name;
        Run(() => Manage = new ManageViewModel(_library.Store, _log, name, item is AvatarItem, isDelete, (message, next) => OnManageClosed(item, isDelete, message, next)));
    }

    [RelayCommand]
    private void AddCategory()
    {
        Status = "";
        Run(() => Manage = new ManageViewModel(_library.Store, _log, "", false, false, (message, added) =>
        {
            Manage = null;
            if (message is null) return;
            _log.Info($"Category added. name=\"{added}\"");
            ReloadAndReport(message, () => Reload(null, added));
        }));
    }

    private void OnManageClosed(object item, bool isDelete, string? message, string? next)
    {
        Manage = null;
        if (message is null) return;
        var (kind, name) = item is CategoryItem target ? ("Category", target.Name) : ("Avatar", ((AvatarItem)item).Name);
        _log.Info(isDelete ? $"{kind} deleted. name=\"{name}\" moved_to=\"{next}\"" : $"{kind} renamed. from=\"{name}\" to=\"{next}\"");

        // 変更した項目で絞り込んでいたら、改名後の名前か、削除時の移動先に合わせる
        var category = item is CategoryItem c && SelectedCategory?.Name == c.Name ? next : null;
        var avatar = item is AvatarItem a && SelectedAvatar == a.Name ? next : null;
        // 開いていたカテゴリは、改名しても開いたままにする
        var expand = !isDelete && item is CategoryItem { IsExpanded: true } ? next : null;
        ReloadAndReport(message, () => Reload(null, category, avatar, expand));
    }

    /// <summary>ピン止めができる項目か。カテゴリは、利用者が追加したものだけ。</summary>
    public static bool CanPin(object? item) => item switch
    {
        CategoryItem c => c.Name != All && LibraryStore.CanPinCategory(c.Name),
        AvatarItem a => a.Name != All,
        _ => item is AssetItem,
    };

    public void TogglePin(object item)
    {
        if (!CanPin(item)) return;
        Run(() =>
        {
            if (item is CategoryItem c) _library.Store.PinCategory(c.Name, !c.IsPinned);
            else if (item is AvatarItem a) _library.Store.PinAvatar(a.Name, !a.IsPinned);
            else if (item is AssetItem asset) _library.Store.PinAsset(asset.Asset.Id, !asset.IsPinned);
            Reload(null);
        });
    }

    /// <summary>長押しで並べ替えられる項目か。対応アバターは、ピン止めしたものだけ。</summary>
    public static bool CanMove(IGroupItem item) => item is PinnedAsset or AvatarItem { IsPinned: true } or CategoryItem { Name: not All };

    /// <summary>並べ替えで動かせる範囲。ピン止めしたアセット、ピン止めしたカテゴリ、残りの境目は越えない。対応アバターは、ピン止めしたものの中だけ。</summary>
    public (int First, int Last) GetMoveRange(IGroupItem item)
    {
        if (item is AvatarItem) return (1, AvatarFilters.Count(a => a.IsPinned));
        var first = 1 + Nodes.OfType<PinnedAsset>().Count();
        if (item is PinnedAsset) return (1, first - 1);
        var pinned = Categories.Count(c => c.IsPinned);
        return item is CategoryItem { IsPinned: true } ? (first, first + pinned - 1) : (first + pinned, Nodes.Count - 1);
    }

    public void MoveNode(IGroupItem item, int index)
    {
        var (first, last) = GetMoveRange(item);
        index = Math.Clamp(index, first, last);
        var from = item is AvatarItem a ? AvatarFilters.IndexOf(a) : Nodes.IndexOf((ITopNode)item);
        if (from < 0 || from == index) return;

        // 項目を動かすと一覧の選択が外れるため、戻す
        _reloading = true;
        var (node, avatar) = (SelectedNode, SelectedAvatar);
        if (item is AvatarItem) AvatarFilters.Move(from, index);
        else Nodes.Move(from, index);
        UpdateGroups();
        SelectedNode = node;
        SelectedAvatar = avatar;
        _reloading = false;
    }

    /// <summary>動かした順番を保存する。保存できなかった場合は、元の順番に戻す。</summary>
    public void SaveOrder(IGroupItem moved)
    {
        var saved = false;
        Run(() =>
        {
            // 分けて保存しないと、ピン止めを外したときに元の位置へ戻れない
            if (moved is PinnedAsset) _library.Store.SetPinnedAssetOrder(Nodes.OfType<PinnedAsset>().Select(p => p.Asset.Asset.Id).ToList());
            else if (moved is AvatarItem) _library.Store.SetPinnedAvatarOrder(AvatarFilters.Where(a => a.IsPinned).Select(a => a.Name).ToList());
            else foreach (var group in Categories.Skip(1).GroupBy(c => c.IsPinned)) _library.Store.SetCategoryOrder(group.Select(c => c.Name).ToList());
            saved = true;
        });
        if (!saved) Run(() => Reload(null));
    }

    // ---- 設定と保存場所

    partial void OnSettingsChanged(SettingsViewModel? oldValue, SettingsViewModel? newValue) => oldValue?.Dispose();

    [RelayCommand]
    private void OpenSettings()
    {
        Status = "";
        Settings = new SettingsViewModel(Theme, Import, new StatsViewModel(_library, _log), new LogViewModel(_log, _shell), Update, _shell, _log, _boothSettingsPath, _library.Files.Folder, OpenStorageCommand, OpenResetCommand, () => Settings = null);
    }

    [RelayCommand]
    private void OpenStorage()
    {
        // リストは元の場所のファイルを指しているため、移すと読み込めなくなる
        if (Import.HasQueue)
        {
            _log.Warning("Storage change blocked. The import list is not empty.");
            Status = "先にインポートリストを空にしてください。";
            return;
        }
        if (Import.IsBusy) // 追加の途中なら、この後でリストに入る
        {
            _log.Warning("Storage change blocked. Packages are being added to the import list.");
            Status = "インポートリストへの追加が終わってから、もう一度お試しください。";
            return;
        }
        Status = "";
        Storage = new StorageViewModel(_library, _shell, _log, message =>
        {
            Storage = null;
            if (Settings is not null) Settings.StorageFolder = _library.Files.Folder;
            ReloadAndReport(message, () => Reload(null));
        });
    }

    [RelayCommand]
    private void OpenReset()
    {
        Status = "";
        Run(() => Reset = new ResetViewModel(_dataFolder, _library, _shell, _log, () => Reset = null));
    }

    // ---- 登録・編集・削除

    [RelayCommand] private void OpenRegister() => OpenEditor(null);

    /// <summary>右クリックメニューから渡されたものを登録画面に出す。</summary>
    public void Receive(IReadOnlyList<string> paths)
    {
        _log.Info($"Files received. count={paths.Count}");
        if (Import.IsOpen) Status = "読み込み画面を閉じてから、もう一度お試しください。";
        else StartRegister(paths);
    }

    /// <summary>ドロップされたものなどを、1件ずつ登録画面に出す。</summary>
    public void StartRegister(IEnumerable<string> paths)
    {
        // 保存場所を移している途中に登録すると、新しい場所へ移らない。アップデートでは、登録の途中でアプリが閉じる
        if (Compatible is not null || Storage is not null || Reset is not null || Update.IsOpen || ExitQuestion.Length > 0 || _isExiting)
        {
            Status = "開いている画面を閉じてから、もう一度お試しください。";
            return;
        }
        var waiting = _pending.Count;
        foreach (var path in paths.Where(p => !_pending.Contains(p))) _pending.Enqueue(path); // 先に入れないと、画面を閉じた時点でアップデートのお知らせが出る
        Manage = null;
        Settings = null;
        DeleteTarget = null;
        if (Editor is null) NextPending();
        else if (Editor is { IsNew: true, HasSource: false } empty && _pending.TryDequeue(out var first)) empty.SetSource(first);
        else if (_pending.Count > waiting) Status = $"登録待ちに追加しました（あと{_pending.Count}件）。";
        UpdatePending();
    }

    private void UpdatePending()
    {
        if (Editor is not null) Editor.PendingCount = _pending.Count;
    }

    private void ClearPending()
    {
        _log.Info($"Pending files cleared. count={_pending.Count}");
        _pending.Clear();
        UpdatePending();
    }

    private void NextPending()
    {
        if (!_pending.TryPeek(out var path)) return;
        OpenEditor(null);
        if (Editor is null)
        {
            // 開けないまま待たせておくと、次に登録画面を開いたときに予告なく出る
            Status += $"\n登録画面を開けなかったため、{_pending.Count}件の登録をキャンセルしました。";
            _pending.Clear();
            return;
        }
        _pending.Dequeue();
        UpdatePending();
        Editor.SetSource(path);
    }

    [RelayCommand]
    private void Edit(AssetItem? target)
    {
        if ((target ?? SelectedAsset) is { } item) OpenEditor(item.Asset);
    }

    private void OpenEditor(Asset? asset)
    {
        Status = "";
        Run(() => Editor = new EditorViewModel(_library, _booth, _boothSettingsPath, _shell, _log, asset, OnEditorClosed, path => StartRegister([path]), ClearPending));
    }

    private void OnEditorClosed(Guid? saved, string message)
    {
        var avatar = saved is not null && Editor is { ShowAvatarName: true, SearchCompatible: true } editor ? editor.AvatarName.Trim() : null;
        Editor = null;
        if (saved is not null && _assets.FirstOrDefault(a => a.Asset.Id == saved) is { } old && _library.Files.Exists(old.Asset)) Import.RemoveMissing(_library.Files.GetRoot(old.Asset)); // 統合時の上書きで削除されたファイルをリストから外す
        if (saved is not null && !Run(() => Reload(saved))) message = $"{message}\n{Status}".Trim();
        // 絞り込みで隠れていると、別のアセットを登録したものと取り違える
        else if (saved is not null && SelectedAsset?.Asset.Id != saved && _assets.FirstOrDefault(a => a.Asset.Id == saved) is { } hidden) Show(hidden, hidden.Info.Category);
        if (avatar is not null) FindCompatible(avatar, message);
        else ShowNext(message);
    }

    // 登録待ちのアセットがあれば次の登録画面を開き、直前の操作の結果を表示する
    private void ShowNext(string message)
    {
        Status = "";
        NextPending(); // 次の画面を開くと知らせが消えるため、結果は後から出す
        if (message.Length > 0) Status = Status.Length > 0 ? $"{message}\n{Status}" : message;
    }

    /// <summary>アバターに対応する衣装と髪型を探す。</summary>
    /// <param name="message">検索結果とともに表示する直前の操作の結果。</param>
    public void FindCompatible(string avatar, string message = "")
    {
        Status = "";
        CompatibleViewModel? finder = null;
        if (Run(() =>
        {
            // 一覧が古いと、改名や削除の前の名前が届く。そのまま使うと、古い名前が新しく登録される
            if (!_library.Store.GetAvatars().Any(a => a.Name.Equals(avatar, StringComparison.OrdinalIgnoreCase))) throw NotFound(avatar);
            finder = new CompatibleViewModel(_library, _booth, BoothSettings.Load(_boothSettingsPath).Enabled, _log, avatar, result =>
            {
                Compatible = null;
                if (!Run(() => Reload(SelectedAsset?.Asset.Id))) result += $"\n{Status}";
                ShowNext(message.Length > 0 ? $"{message}\n{result}" : result);
            });
            Compatible = finder.FindSaved() ? finder : null;
        })) return;
        var error = finder is { Found: > 0 }
            ? $"衣装・髪型{finder.Found}件の「対応アバター」に「{avatar}」を追加しましたが、途中で停止しました。（{Status}）"
            : $"対応する衣装・髪型を探せませんでした。（{Status}）";
        Run(() => Reload(SelectedAsset?.Asset.Id)); // 失敗する前に追加した分を反映する
        ShowNext($"{message}\n{error}".Trim());
    }

    [RelayCommand] private void AskDelete(AssetItem? target) => DeleteTarget = target ?? SelectedAsset;
    [RelayCommand] private void CancelDelete() => DeleteTarget = null;

    [RelayCommand]
    private void Delete()
    {
        if (DeleteTarget is not { } item) return;
        DeleteTarget = null;
        Run(() =>
        {
            var folder = _library.Files.GetRoot(item.Asset);
            _library.Delete(item.Asset);
            // コピー方式ではファイルも消えるため、リストに残すと読み込めない
            var removed = item.Asset.Storage == StorageMode.Copy ? Import.RemoveUnder(folder) : 0;
            _log.Info($"Asset deleted. title=\"{item.Info.Title}\" storage={item.Asset.Storage}");
            ReloadAndReport($"「{item.Info.Title}」を削除しました。" + (removed > 0 ? $"インポートリストからも{removed}件を外しました。" : ""), () => Reload(null));
        });
    }

    // ---- 終了

    /// <summary>ウィンドウを閉じてよいか。途中の処理や入力があれば、確認を出してfalseを返す。</summary>
    public bool CanExit()
    {
        if (_isExiting) return false; // 後始末を待っている
        var reason =
            Editor is { IsBusy: true } ? "アセットの保存中です。終了すると保存を中止します。" :
            Compatible is { IsBusy: true } ? "BOOTHで衣装・髪型の対応状況を確認しています。アプリを終了すると確認は中止されますが、それまでに追加した情報は残ります。" :
            Compatible is not null && _pending.Count > 0 ? $"終了すると、待機中の{_pending.Count}件の登録がキャンセルされます。" :
            Storage is { IsAskingDelete: true, IsBusy: true } ? "元のファイルを削除しています。終了すると、一部が残ることがあります。" :
            Storage is { IsAskingDelete: true } ? "保存場所を変更しました。このまま終了すると、元のファイルは残ります。" :
            Storage is { IsBusy: true } ? "ファイルを移動しています。終了すると移動を中止し、元の保存場所を引き続き使用します。" :
            Reset is { IsBusy: true } ? "リセット中です。終了しても、次回の起動時にリセットを再開します。" :
            Import.IsBusy ? "Unityへの読み込みを準備しています。終了すると、処理を中止します。" :
            _pending.Count > 0 && Editor is { IsNew: false } ? $"終了すると、編集中の内容は保存されず、待機中の{_pending.Count}件の登録もキャンセルされます。" :
            _pending.Count > 0 ? $"終了すると、現在のアセットを含む{_pending.Count + 1}件の登録がキャンセルされます。" :
            Editor is { IsNew: false } or { HasSource: true } ? "終了すると、入力した内容は保存されません。" : "";
        ExitQuestion = reason;
        return reason.Length == 0;
    }

    private void RefreshExitQuestion(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "IsBusy" or nameof(StorageViewModel.IsAskingDelete)) UpdateExitQuestion();
    }

    private void UpdateExitQuestion()
    {
        if (ExitQuestion.Length > 0) CanExit();
    }

    [RelayCommand] private void CancelExit() => ExitQuestion = "";

    /// <summary>処理を中止し、後始末が終わってから閉じる。</summary>
    [RelayCommand]
    private async Task Exit()
    {
        _isExiting = true;
        ExitQuestion = "";
        _pending.Clear();
        _log.Info("Exit requested while working.");
        if (Editor is { IsBusy: true }) Editor.CancelCommand.Execute(null);
        if (Compatible is { IsBusy: true }) Compatible.CancelCommand.Execute(null);
        if (Storage is { IsBusy: true }) Storage.CancelCommand.Execute(null);
        if (Import.IsBusy) Import.CloseCommand.Execute(null);
        Status = "処理を中止しています…";
        for (var i = 0; i < 200 && (Editor is { IsBusy: true } || Compatible is { IsBusy: true } || Storage is { IsBusy: true } || Import.IsBusy); i++) await Task.Delay(50);
        _shell.Exit();
    }

    // ---- キー操作

    /// <summary>Escで、いちばん手前の画面を取り消す。</summary>
    public bool CancelTop()
    {
        if (ExitQuestion.Length > 0) return Execute(CancelExitCommand);
        if (Update.IsOpen) return Execute(Update.CloseCommand);
        if (Import.IsOpen) return Execute(Import.InstallQuestion.Length > 0 ? Import.AnswerInstallCommand : Import.CloseCommand, false);
        if (DeleteTarget is not null) return Execute(CancelDeleteCommand);
        if (Reset is not null) return Execute(Reset.CancelCommand);
        if (Storage is not null) return Execute(Storage.IsAskingDelete ? null : Storage.CancelCommand);
        if (Settings is not null) return Execute(Settings.CloseCommand);
        if (Manage is not null) return Execute(Manage.CancelCommand);
        if (Compatible is not null) return Execute(Compatible.CancelCommand);
        return Editor is not null && Execute(Editor.CancelCommand);
    }

    /// <summary>Enterで、いちばん手前の画面を確定する。削除、リセット、終了、プロジェクトへの追加、アップデートは、誤操作を防ぐため行わない。</summary>
    public bool ConfirmTop()
    {
        if (ExitQuestion.Length > 0) return false;
        if (Update.IsOpen) return Update.IsDone && Execute(Update.CloseCommand);
        if (Import.IsOpen) return Execute(Import.InstallQuestion.Length > 0 ? null : Import.ImportCommand);
        if (DeleteTarget is not null || Storage is not null || Reset is not null || Settings is not null) return false;
        if (Manage is not null) return Execute(Manage.IsRename ? Manage.RenameCommand : null);
        if (Compatible is not null) return Execute(Compatible.StartCommand);
        return Editor is not null && Execute(Editor.IsComparing ? Editor.ApplyChangesCommand : Editor.SaveCommand);
    }

    private static bool Execute(ICommand? command, object? parameter = null)
    {
        if (command?.CanExecute(parameter) != true) return false;
        command.Execute(parameter);
        return true;
    }

    /// <summary>一覧が古く、もうないものを操作したときに知らせる。</summary>
    internal static LibraryException NotFound(string name) => new($"「{name}」が見つかりません。すでに変更または削除されています。アプリを再起動してください。");

    // 読み直しに失敗しても、操作が成功したことは知らせる
    private void ReloadAndReport(string message, Action reload) => Status = Run(reload) ? message : $"{message}\n{Status}".Trim();

    /// <returns>成功したか。失敗した場合は、理由をStatusに出す。</returns>
    private bool Run(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
            _log.Error("Operation failed.", ex);
            Status = ex.Message;
            return false;
        }
    }
}
