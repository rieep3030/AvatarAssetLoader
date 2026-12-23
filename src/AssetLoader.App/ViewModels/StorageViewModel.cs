using AssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

/// <summary>管理フォルダの場所の確認と変更。</summary>
public sealed partial class StorageViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly IShell _shell;
    private readonly Action<string> _closed;
    private CancellationTokenSource? _running;
    private string _oldFolder = "";
    private IReadOnlyList<MovedFile> _moved = [];

    [ObservableProperty] private string _current;
    [ObservableProperty] private string _size = "計算しています…";
    [ObservableProperty] private string _progress = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _error = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTarget))]
    [NotifyCanExecuteChangedFor(nameof(MoveCommand))]
    private string _target = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose))]
    [NotifyCanExecuteChangedFor(nameof(MoveCommand), nameof(PickCommand), nameof(DeleteOldCommand), nameof(KeepOldCommand))]
    private bool _isBusy;

    /// <summary>移し終え、元のファイルを消すかどうかを尋ねている。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose), nameof(OldExplanation))]
    private bool _isAskingDelete;

    public StorageViewModel(AssetLibrary library, IShell shell, Action<string> closed)
    {
        (_library, _shell, _closed, _current) = (library, shell, closed, library.Files.Folder);
        _ = LoadSizeAsync();
    }

    public bool HasTarget => Target.Length > 0;
    public bool CanChoose => !IsBusy && !IsAskingDelete;
    public string OldExplanation => $"元の場所に残っているファイル（{Format(_moved.Sum(f => f.Length))}）を削除しますか？ 削除すると元に戻せません。\n{_oldFolder}";

    private static string Format(long bytes) => bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.0} MB" : $"{bytes / 1024d / 1024d / 1024d:0.0} GB";

    private async Task LoadSizeAsync()
    {
        try
        {
            var folder = Current;
            Size = Format(await Task.Run(() => AssetFolderMover.GetSize(folder)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Size = "確認できませんでした";
        }
    }

    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Pick()
    {
        if (await _shell.PickFolderAsync("新しい保存場所を選ぶ") is not { } folder) return;
        var target = AssetFolderMover.TargetIn(folder);
        try
        {
            Error = AssetFolderMover.Check(Current, target) ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"選んだフォルダの中を確認できません。別のフォルダを選んでください。（{ex.Message}）";
        }
        Target = Error.Length == 0 ? target : "";
    }

    private bool CanMove => !IsBusy && HasTarget;

    [RelayCommand(CanExecute = nameof(CanMove))]
    private async Task Move()
    {
        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Error = "";
        Percent = 0;
        try
        {
            _oldFolder = Current;
            _moved = await _library.MoveFilesAsync(Target, new Progress<MoveProgress>(p => (Percent, Progress) = (p.Percent, $"コピーして照合しています… {p.FileName}")), cts.Token);
            Current = _library.Files.Folder;
            Target = "";
            if (_moved.Count == 0) _closed("保存場所を変更しました。");
            else IsAskingDelete = true;
        }
        catch (OperationCanceledException)
        {
            Error = "取り消しました。保存場所は変わっていません。";
        }
        catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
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

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task DeleteOld()
    {
        IsBusy = true;
        Progress = "元のファイルを削除しています…";
        try
        {
            var left = await AssetFolderMover.DeleteOldAsync(_oldFolder, _moved);
            _closed(left == 0 ? "保存場所を変更し、元のファイルを削除しました。" : $"保存場所を変更しました。コピー後に変わったファイル{left}件は、元の場所に残しています。");
        }
        catch (LibraryException ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Progress = "";
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void KeepOld() => _closed($"保存場所を変更しました。元のファイルは残しています: {_oldFolder}");

    /// <summary>移動中なら中止し、そうでなければ閉じる。</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else _closed("");
    }
}
