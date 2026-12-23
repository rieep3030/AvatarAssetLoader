using System.Collections.ObjectModel;
using AssetLoader.Core.Booth;
using AssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AssetLoader.ViewModels;

public sealed partial class AvatarChoice(string name, bool isChecked) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool _isChecked = isChecked;
}

/// <summary>アセットの新規登録と編集。</summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly IShell _shell;
    private readonly Asset? _editing;
    private readonly IReadOnlyList<Asset> _existing;
    private readonly Action<Guid?, string> _closed;
    private CancellationTokenSource? _running;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _sourcePath = "";

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _shop = "";
    [ObservableProperty] private string _boothId = "";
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
    public EditorViewModel(AssetLibrary library, IShell shell, Asset? editing, Action<Guid?, string> closed)
    {
        (_library, _shell, _editing, _closed) = (library, shell, editing, closed);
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
    }

    public ObservableCollection<string> Categories { get; }
    public ObservableCollection<AvatarChoice> Avatars { get; }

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
        var same = int.TryParse(value.Trim(), out var id) ? _existing.FirstOrDefault(a => a.Info.BoothId == id && a.Id != _editing?.Id) : null;
        Notice = same is null ? "" : $"同じ商品IDの「{same.Info.Title}」が登録済みです。";
    }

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

        var name = Path.GetFileName(SourcePath);
        var hint = FolderNameParser.Parse(name);
        Title = hint.SearchText.Length > 0 ? hint.SearchText : name;
        BoothId = hint.IdCandidates.Count == 1 ? hint.IdCandidates[0].ToString() : "";
        if (hint.IdCandidates.Count > 1) Notice = $"商品IDの候補が複数あります: {string.Join("、", hint.IdCandidates)}";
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

        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Error = "";
        try
        {
            _library.Store.AddCategory(info.Category);
            if (_editing is not null)
            {
                _library.Store.Update(_editing.Id, info);
                _closed(_editing.Id, "保存しました。");
                return;
            }

            Progress = "取り込んでいます…";
            var mode = IsCopy ? StorageMode.Copy : StorageMode.Reference;
            var (asset, warnings) = await _library.RegisterAsync(SourcePath, mode, info, new Progress<string>(f => Progress = $"取り込んでいます… {f}"), cts.Token);
            _closed(asset.Id, warnings.Count == 0 ? "登録しました。" : $"登録しました。一部は圧縮ファイルのままです: {string.Join(" ", warnings)}");
        }
        catch (OperationCanceledException)
        {
            Error = "取り消しました。";
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
        }
        finally
        {
            _running = null;
            IsBusy = false;
            Progress = "";
        }
    }

    private string? Validate(out int? boothId)
    {
        boothId = null;
        if (Title.Trim().Length == 0) return "名前を入力してください。";
        if (Category is null) return "カテゴリを選んでください。";
        if (IsAvatar && AvatarName.Trim().Length == 0) return "アバター名を入力してください。衣装などの対応アバターを選ぶときに使います。";
        if (BoothId.Trim().Length == 0) return null;
        if (!int.TryParse(BoothId.Trim(), out var id) || id <= 0) return "BOOTH商品IDは数字で入力してください。";
        boothId = id;
        return null;
    }

    /// <summary>取り込み中なら中止し、そうでなければ閉じる。</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else _closed(null, "");
    }
}
