using System.Collections.ObjectModel;
using AssetLoader.Models;
using AssetLoader.Core.Booth;
using AssetLoader.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

public sealed partial class RegisterViewModel : ObservableObject
{
    [ObservableProperty] private string _folderName = "セーラーワンピース_v1.2";
    [ObservableProperty] private string _lookupMessage = "";
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _shop = "";
    [ObservableProperty] private string _boothId = "";
    [ObservableProperty] private string? _category;
    [ObservableProperty] private bool _isCopy = true;
    [ObservableProperty] private bool _isReference;
    [ObservableProperty] private BoothCandidate? _selectedCandidate;

    public ObservableCollection<BoothCandidate> Candidates { get; } = [];
    public IReadOnlyList<string> Categories { get; } = SampleData.Assets.Select(a => a.Category).Distinct().ToList();
    public IReadOnlyList<string> Avatars { get; } = ["ミナト", "ユズ"];

    /// <summary>フォルダ名の解析は実動作。BOOTHへの照会は見本データで代用する。</summary>
    [RelayCommand]
    private void Lookup()
    {
        Candidates.Clear();
        SelectedCandidate = null;
        Title = Shop = BoothId = "";
        Category = null;

        var hint = FolderNameParser.Parse(FolderName);
        if (hint.IdCandidates.Count == 1)
        {
            LookupMessage = $"商品ID {hint.IdCandidates[0]} を見つけました。内容を確認してください。";
            Candidates.Add(SampleData.Candidates[0] with { Id = hint.IdCandidates[0] });
            SelectedCandidate = Candidates[0];
        }
        else if (hint.IdCandidates.Count > 1)
        {
            LookupMessage = "商品IDの候補が複数あります。正しいものを選んでください。";
            foreach (var (id, sample) in hint.IdCandidates.Zip(SampleData.Candidates))
                Candidates.Add(sample with { Id = id });
        }
        else if (hint.SearchText.Length > 0)
        {
            LookupMessage = $"「{hint.SearchText}」で検索しました。該当する商品を選んでください。";
            foreach (var candidate in SampleData.Candidates) Candidates.Add(candidate);
        }
        else
        {
            LookupMessage = "手がかりがありません。下の欄に直接入力してください。";
        }
    }

    partial void OnSelectedCandidateChanged(BoothCandidate? value)
    {
        if (value is null) return;
        Title = value.Name;
        Shop = value.Shop;
        BoothId = value.Id.ToString();
        Category = value.Category;
    }
}
