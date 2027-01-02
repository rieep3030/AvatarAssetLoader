using System.Collections.ObjectModel;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

/// <summary>カテゴリの追加と、カテゴリか対応アバターの改名・削除。</summary>
public sealed partial class ManageViewModel : ObservableObject
{
    private readonly LibraryStore _store;
    private readonly AppLog _log;
    private readonly string _name;
    private readonly Avatar? _avatar; // カテゴリならnull
    private readonly IReadOnlyList<Avatar> _avatars;
    private readonly int _count;
    private readonly Action<string?, string?> _closed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MergeNote))]
    private string _newName;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    private string? _destination;

    [ObservableProperty] private string _error = "";

    /// <param name="name">改名・削除するものの名前。空なら、カテゴリを追加する。</param>
    /// <param name="closed">閉じるときに呼ぶ。変更した場合は結果の文と、続けて選んでおく名前を渡す。取り消した場合はnull。</param>
    public ManageViewModel(LibraryStore store, AppLog log, string name, bool isAvatar, bool isDelete, Action<string?, string?> closed)
    {
        (_store, _log, _name, _newName, IsDelete, _closed) = (store, log, name, name, isDelete, closed);
        _avatars = store.GetAvatars();
        _avatar = isAvatar ? _avatars.FirstOrDefault(a => a.Name == name) ?? throw MainViewModel.NotFound(name) : null;
        if (!isAvatar && !IsAdd && !store.GetCategories().Contains(name)) throw MainViewModel.NotFound(name);
        _count = store.GetAssets().Count(a => isAvatar ? a.Info.Avatars.Contains(name) : a.Info.Category == name);
        // アバターへ移すにはアバター名が必要なため、移動先に出さない
        Destinations = [.. store.GetCategories().Where(c => c != name && c != LibraryStore.AvatarCategory)];
    }

    public ObservableCollection<string> Destinations { get; }
    public bool IsDelete { get; }
    public bool IsRename => !IsDelete;
    private bool IsAdd => _name.Length == 0;
    public string Heading => IsAdd ? "追加するカテゴリの名前" : IsDelete ? $"「{_name}」を削除しますか？" : $"「{_name}」の新しい名前";
    public string RenameLabel => IsAdd ? "追加する" : "変更する";

    /// <summary>本体のアセットがあるアバターは、名前だけを消せない。</summary>
    public bool IsBlocked => IsDelete && _avatar?.AssetId is not null;
    public bool CanConfirmDelete => IsDelete && !IsBlocked;
    public bool NeedsDestination => IsDelete && _avatar is null && _count > 0;

    public string Explanation
    {
        get
        {
            if (!IsDelete) return "";
            if (IsBlocked) return "このアバターの本体が登録されています。先にアセット一覧から本体を削除してください。";
            if (_count == 0) return "使っているアセットはありません。";
            return _avatar is null
                ? $"{_count}件のアセットを選択したカテゴリに移し、カテゴリ「{_name}」を削除します。"
                : $"{_count}件のアセットの対応アバターから「{_name}」を外します。アセットの登録とファイルは残ります。";
        }
    }

    /// <summary>改名先と同じ名前のアバターがあり、1つにまとまる場合の説明。</summary>
    public string MergeNote =>
        _avatar is not null && _avatars.FirstOrDefault(a => a.Id != _avatar.Id && SameAvatarName(a.Name, NewName.Trim())) is { } other
            ? $"「{other.Name}」はすでに登録されています。名前を変更すると、2つのアバターが統合されます。この操作は元に戻せません。"
            : "";

    // DBのCOLLATE NOCASEに合わせ、半角英字だけ大文字と小文字を区別しない
    private static bool SameAvatarName(string a, string b) =>
        a.Length == b.Length && a.Zip(b).All(p => p.First == p.Second || (char.IsAscii(p.First) && char.IsAscii(p.Second) && char.ToLowerInvariant(p.First) == char.ToLowerInvariant(p.Second)));

    [RelayCommand]
    private void Rename()
    {
        var name = NewName.Trim();
        if (IsAdd)
        {
            Add(name);
            return;
        }
        if (name == _name)
        {
            _closed(null, null);
            return;
        }
        Run($"「{_name}」を「{name}」に変更しました！", name, () =>
        {
            if (_avatar is not null) _store.RenameAvatar(_avatar.Id, name);
            else _store.RenameCategory(_name, name);
        });
    }

    private void Add(string name)
    {
        if (name.Length == 0) Error = "名前を入力してください。";
        else Run($"カテゴリ「{name}」を追加しました！", name, () =>
        {
            if (name == MainViewModel.All || _store.GetCategories().Contains(name)) throw new LibraryException($"「{name}」はすでに使われています。別の名前を入力してください。");
            _store.AddCategory(name);
        });
    }

    private bool CanDelete => CanConfirmDelete && (!NeedsDestination || Destination is not null);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete() => Run($"「{_name}」を削除しました。", Destination, () =>
    {
        if (_avatar is not null) _store.DeleteAvatar(_avatar.Id);
        else _store.DeleteCategory(_name, Destination);
    });

    [RelayCommand] private void Cancel() => _closed(null, null);

    private void Run(string done, string? next, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException)
        {
            if (ex is SqliteException) _log.Error("Failed to change the category or avatar.", ex);
            Error = ex.Message;
            return;
        }
        _closed(done, next);
    }
}
