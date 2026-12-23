using System.Collections.ObjectModel;
using AssetLoader.Core.Booth;
using AssetLoader.Core.Library;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AssetLoader.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const string All = "すべて";
    private const int MaxFilesShown = 200;

    private readonly IShell _shell;
    private readonly AssetLibrary _library;
    private readonly BoothClient _booth;
    private readonly string _boothSettingsPath;
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly Queue<string> _pending = new();
    private List<AssetItem> _assets = [];
    private bool _reloading;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private CategoryItem? _selectedCategory;
    [ObservableProperty] private string? _selectedAvatar = All;
    [ObservableProperty] private EditorViewModel? _editor;
    [ObservableProperty] private ManageViewModel? _manage;
    [ObservableProperty] private StorageViewModel? _storage;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isMissing;
    [ObservableProperty] private string _filesNote = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteExplanation))]
    private AssetItem? _deleteTarget;

    [ObservableProperty] private AssetItem? _selectedAsset;

    public MainViewModel(IShell shell, string dataFolder)
    {
        _shell = shell;
        _library = new AssetLibrary(dataFolder);
        _booth = new BoothClient(Path.Combine(dataFolder, "booth"));
        _boothSettingsPath = Path.Combine(dataFolder, "booth.json");
        Import = new ImportViewModel(shell, dataFolder);
        Import.Queue.CollectionChanged += (_, _) => UpdateQueued();
        Reload(null);
    }

    public ImportViewModel Import { get; }
    public ObservableCollection<CategoryItem> Categories { get; } = [];
    public ObservableCollection<string> AvatarFilters { get; } = [];
    public ObservableCollection<AssetItem> VisibleAssets { get; } = [];
    public ObservableCollection<FileItem> Files { get; } = [];

    public bool IsLibraryEmpty => _assets.Count == 0;
    public bool IsNoMatch => _assets.Count > 0 && VisibleAssets.Count == 0;
    public string DeleteExplanation => DeleteTarget?.Asset.Storage == StorageMode.Reference
        ? "AssetLoaderの登録だけを消します。元の場所にあるファイルは残ります。"
        : "登録と、管理フォルダにコピーしたファイルを完全に削除します。元に戻せません。登録に使った元のファイルには触れません。";

    public void Dispose()
    {
        _booth.Dispose();
        _library.Dispose();
    }

    // ---- 一覧

    private void Reload(Guid? select, string? newCategory = null, string? newAvatar = null)
    {
        _reloading = true;
        var category = newCategory ?? SelectedCategory?.Name;
        var avatar = newAvatar ?? SelectedAvatar;

        var names = _library.Store.GetCategories();
        _assets = _library.Store.GetAssets().Select(a => new AssetItem(a, names.ToList().IndexOf(a.Info.Category))).ToList();

        Categories.Clear();
        Categories.Add(new CategoryItem(All, _assets.Count));
        foreach (var name in names) Categories.Add(new CategoryItem(name, _assets.Count(a => a.Info.Category == name)));
        SelectedCategory = Categories.FirstOrDefault(c => c.Name == category) ?? Categories[0];

        AvatarFilters.Clear();
        AvatarFilters.Add(All);
        foreach (var a in _library.Store.GetAvatars()) AvatarFilters.Add(a.Name);
        SelectedAvatar = AvatarFilters.Contains(avatar ?? All) ? avatar ?? All : All;

        _reloading = false;
        Filter(select ?? SelectedAsset?.Asset.Id);
        _ = LoadImagesAsync(_assets);
    }

    private async Task LoadImagesAsync(List<AssetItem> assets)
    {
        foreach (var asset in assets)
        {
            if (asset.Info.BoothId is not { } id) continue;
            if (!_images.TryGetValue(id, out var image))
            {
                if (_booth.FindImage(id) is not { } path) continue;
                image = await Task.Run(() => AssetItem.LoadImage(path));
                if (image is null) continue;
                if (!_images.TryAdd(id, image)) image = _images[id];
            }
            if (_assets != assets) return; // 読んでいる間に一覧が作り直された
            asset.Image = image;
        }
    }

    partial void OnSearchTextChanged(string value) => Filter(SelectedAsset?.Asset.Id);
    partial void OnSelectedCategoryChanged(CategoryItem? value) => Filter(SelectedAsset?.Asset.Id);
    partial void OnSelectedAvatarChanged(string? value) => Filter(SelectedAsset?.Asset.Id);

    private void Filter(Guid? select)
    {
        if (_reloading) return;
        var words = SearchText.Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries);
        VisibleAssets.Clear();
        foreach (var asset in _assets)
        {
            if (SelectedCategory is { } c && c.Name != All && asset.Info.Category != c.Name) continue;
            if (SelectedAvatar is { } a && a != All && !asset.IsFor(a)) continue;
            if (asset.Matches(words)) VisibleAssets.Add(asset);
        }
        SelectedAsset = VisibleAssets.FirstOrDefault(a => a.Asset.Id == select) ?? VisibleAssets.FirstOrDefault();
        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(IsNoMatch));
    }

    // ---- ファイル

    partial void OnSelectedAssetChanged(AssetItem? value) => _ = LoadFilesAsync(value);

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
            if (SelectedAsset != item) return;
            IsMissing = true;
            FilesNote = item.IsReference
                ? $"元の場所にファイルが見つかりません。\n{item.Asset.ReferencePath}"
                : "管理フォルダにファイルが見つかりません。";
            return;
        }

        if (SelectedAsset != item) return; // 読んでいる間に別のアセットが選ばれた
        Files.Clear();
        foreach (var file in files.Take(MaxFilesShown)) Files.Add(new FileItem(file));
        if (files.Count > MaxFilesShown) FilesNote = $"ほか{files.Count - MaxFilesShown}件は「フォルダを開く」で確認できます。";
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
    private async Task OpenFolder()
    {
        if (SelectedAsset is not { } item) return;
        var root = _library.Files.GetRoot(item.Asset);
        if (!await _shell.OpenFolderAsync(File.Exists(root) ? Path.GetDirectoryName(root)! : root)) Status = "フォルダを開けませんでした。";
    }

    [RelayCommand]
    private async Task OpenBoothPage()
    {
        if (SelectedAsset?.Info.BoothId is { } id && !await _shell.OpenUrlAsync(BoothLink.ItemPage(id))) Status = "ブラウザを開けませんでした。";
    }

    [RelayCommand]
    private async Task RelocateToFolder()
    {
        if (SelectedAsset is { IsReference: true } item) SetLocation(item, await _shell.PickFolderAsync($"「{item.Info.Title}」の移動先を選ぶ"));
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
            Status = "圧縮ファイルは参照できません。展開したフォルダを選んでください。";
            return;
        }
        Run(() =>
        {
            _library.Store.SetReferencePath(item.Asset.Id, Path.TrimEndingDirectorySeparator(path));
            Reload(item.Asset.Id);
            Status = "場所を更新しました。";
        });
    }

    // ---- カテゴリと対応アバターの整理

    /// <summary>右クリックで改名・削除できる項目か。「アバター」カテゴリは対応アバターの仕組みと結び付いているため除く。</summary>
    public static bool CanManage(object? item) => item switch
    {
        CategoryItem c => c.Name is not (All or LibraryStore.AvatarCategory),
        string avatar => avatar != All,
        _ => false,
    };

    public void OpenManage(object item, bool isDelete)
    {
        if (!CanManage(item)) return;
        Status = "";
        var name = (item as CategoryItem)?.Name ?? (string)item;
        Run(() => Manage = new ManageViewModel(_library.Store, name, item is string, isDelete, (message, next) => OnManageClosed(item, message, next)));
    }

    private void OnManageClosed(object item, string? message, string? next)
    {
        Manage = null;
        if (message is null) return;

        // 変更した項目で絞り込んでいたら、改名後の名前か、削除時の移動先に合わせる
        var category = item is CategoryItem c && SelectedCategory?.Name == c.Name ? next : null;
        var avatar = item is string name && SelectedAvatar == name ? next : null;
        Run(() => Reload(null, category, avatar));
        Status = message;
    }

    // ---- 保存場所

    [RelayCommand]
    private void OpenStorage()
    {
        // リストは元の場所のファイルを指しているため、移すと読み込めなくなる
        if (Import.HasQueue)
        {
            Status = "保存場所を変える前に、インポートリストを空にしてください。";
            return;
        }
        Status = "";
        Storage = new StorageViewModel(_library, _shell, message =>
        {
            Storage = null;
            Run(() => Reload(null));
            Status = message;
        });
    }

    // ---- 登録・編集・削除

    [RelayCommand] private void OpenRegister() => OpenEditor(null);

    /// <summary>ドロップされたものを1件ずつ登録画面に出す。</summary>
    public void StartRegister(IEnumerable<string> paths)
    {
        if (Storage is not null) return; // 移している途中に登録すると、新しい場所へ移らない
        Manage = null;
        foreach (var path in paths) _pending.Enqueue(path);
        if (Editor is null) NextPending();
    }

    private void NextPending()
    {
        if (!_pending.TryDequeue(out var path)) return;
        OpenEditor(null);
        Editor?.SetSource(path);
    }

    [RelayCommand]
    private void Edit()
    {
        if (SelectedAsset is { } item) OpenEditor(item.Asset);
    }

    private void OpenEditor(Asset? asset)
    {
        Status = "";
        Run(() => Editor = new EditorViewModel(_library, _booth, _boothSettingsPath, _shell, asset, OnEditorClosed));
    }

    private void OnEditorClosed(Guid? saved, string message)
    {
        Editor = null;
        if (saved is not null)
        {
            Run(() => Reload(saved));
            Status = message;
        }
        NextPending();
        if (_pending.Count > 0) Status = $"登録待ちが、あと{_pending.Count}件あります。";
    }

    [RelayCommand] private void AskDelete() => DeleteTarget = SelectedAsset;
    [RelayCommand] private void CancelDelete() => DeleteTarget = null;

    [RelayCommand]
    private void Delete()
    {
        if (DeleteTarget is not { } item) return;
        DeleteTarget = null;
        Run(() =>
        {
            _library.Delete(item.Asset);
            Reload(null);
            Status = $"「{item.Info.Title}」を削除しました。";
        });
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
        }
    }
}
