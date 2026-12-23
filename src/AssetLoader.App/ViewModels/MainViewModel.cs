using System.Collections.ObjectModel;
using AssetLoader.Models;
using AssetLoader.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private const string All = "すべて";
    private const string NotImplemented = "画面試作のため、この操作はまだ実行されません。";

    private readonly IReadOnlyList<Asset> _assets = SampleData.Assets;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private CategoryItem? _selectedCategory;
    [ObservableProperty] private string _selectedAvatar = All;
    [ObservableProperty] private Asset? _selectedAsset;
    [ObservableProperty] private RegisterViewModel? _register;
    [ObservableProperty] private bool _isImportOpen;
    [ObservableProperty] private string _status = "";

    public MainViewModel()
    {
        Categories = [new(All, _assets.Count), .. _assets.GroupBy(a => a.Category).Select(g => new CategoryItem(g.Key, g.Count()))];
        AvatarFilters = [All, .. _assets.SelectMany(a => a.Avatars).Distinct()];
        SelectedCategory = Categories[0];
    }

    public IReadOnlyList<CategoryItem> Categories { get; }
    public IReadOnlyList<string> AvatarFilters { get; }
    public ObservableCollection<Asset> VisibleAssets { get; } = [];
    public ObservableCollection<AssetFile> Queue { get; } = [];
    public ObservableCollection<string> Conflicts { get; } = [];

    public bool IsEmpty => VisibleAssets.Count == 0;
    public bool HasQueue => Queue.Count > 0;
    public bool HasConflicts => Conflicts.Count > 0;
    public string QueueLabel => $"インポートリスト　{Queue.Count}件";
    public string ImportLabel => Queue.Count > 1 ? $"{Queue.Count}件を結合してUnityで開く" : "Unityで開く";

    partial void OnSearchTextChanged(string value) => Refresh();
    partial void OnSelectedCategoryChanged(CategoryItem? value) => Refresh();
    partial void OnSelectedAvatarChanged(string value) => Refresh();

    private void Refresh()
    {
        var words = SearchText.Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries);
        var selected = SelectedAsset;

        VisibleAssets.Clear();
        foreach (var asset in _assets)
        {
            if (SelectedCategory is { } c && c.Name != All && asset.Category != c.Name) continue;
            if (SelectedAvatar is not (null or All) && !asset.Avatars.Contains(SelectedAvatar)) continue;

            string[] fields = [asset.Title, asset.Shop, asset.Memo, .. asset.Tags, .. asset.Avatars];
            if (words.All(w => fields.Any(f => f.Contains(w, StringComparison.OrdinalIgnoreCase))))
                VisibleAssets.Add(asset);
        }

        SelectedAsset = selected is not null && VisibleAssets.Contains(selected) ? selected : VisibleAssets.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void ToggleQueue(AssetFile file)
    {
        if (!Queue.Remove(file)) Queue.Add(file);
        file.IsQueued = Queue.Contains(file);
        QueueChanged();
    }

    [RelayCommand]
    private void ClearQueue()
    {
        foreach (var file in Queue) file.IsQueued = false;
        Queue.Clear();
        QueueChanged();
    }

    private void QueueChanged()
    {
        Conflicts.Clear();
        foreach (var conflict in PackageConflictChecker.Check(Queue)) Conflicts.Add(conflict);

        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(QueueLabel));
        OnPropertyChanged(nameof(ImportLabel));
        if (!HasQueue) IsImportOpen = false;
    }

    [RelayCommand]
    private void OpenRegister()
    {
        Register = new RegisterViewModel();
        Register.LookupCommand.Execute(null);
    }

    [RelayCommand] private void CloseRegister() => Register = null;
    [RelayCommand] private void OpenImport() => IsImportOpen = true;
    [RelayCommand] private void CloseImport() => IsImportOpen = false;

    /// <summary>未実装の操作。ダイアログを閉じて、その旨を画面下に表示する。</summary>
    [RelayCommand]
    private void Stub()
    {
        Register = null;
        IsImportOpen = false;
        Status = NotImplemented;
    }
}
