using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.ViewModels;

/// <summary>管理フォルダの場所の確認と変更。</summary>
public sealed partial class StorageViewModel : ObservableObject
{
    private readonly AssetLibrary _library;
    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly Action<string> _closed;
    private CancellationTokenSource? _running;
    private string _oldFolder = "";
    private bool _allowMissing;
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

    public StorageViewModel(AssetLibrary library, IShell shell, AppLog log, Action<string> closed)
    {
        (_library, _shell, _log, _closed, _current) = (library, shell, log, closed, library.Files.Folder);
        _ = LoadSizeAsync();
    }

    public bool HasTarget => Target.Length > 0;
    public bool CanChoose => !IsBusy && !IsAskingDelete;
    public string OldExplanation => $"移動元のファイル（{FileSize.Format(_moved.Sum(f => f.Length))}）を削除しますか？ この操作は元に戻せません。\n{_oldFolder}";

    private async Task LoadSizeAsync()
    {
        try
        {
            var folder = Current;
            var unregistered = _library.Files.FindUnregistered(_library.Store.GetAssets());
            var (size, extra) = await Task.Run(() => (AssetFolderMover.GetSize(folder), unregistered.Sum(f => AssetFolderMover.GetAssetSize(f))));
            Size = FileSize.Format(size);
            if (unregistered.Count == 0) return;
            Size += $"（うち、登録されていないフォルダ {unregistered.Count}件: {FileSize.Format(extra)}）";
            _log.Warning($"Unregistered folders found. count={unregistered.Count} paths=\"{string.Join("|", unregistered)}\"");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _log.Warning("Failed to check the storage size.", ex);
            Size = "確認できませんでした";
        }
    }

    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Pick()
    {
        if (await _shell.PickFolderAsync("新しい保存場所を選ぶ") is not { } folder) return;
        var target = AssetFolderMover.TargetIn(folder);
        _allowMissing = false;
        try
        {
            Error = AssetFolderMover.Check(Current, target) ?? "";
            if (Error.Length > 0) _log.Warning($"Storage folder rejected. path=\"{target}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Failed to check the storage folder. path=\"{target}\"", ex);
            Error = $"選択したフォルダの内容を確認できません。別のフォルダを選んでください。（{ex.Message}）";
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
            if (!_allowMissing && _library.CountMissing() is > 0 and var missing && _library.Files.IsDriveReady)
            {
                _allowMissing = true;
                _log.Warning($"Some assets are missing. count={missing}");
                Error = !Directory.Exists(Current)
                    ? $"現在の保存先フォルダが見つかりません。フォルダを移動した場合や名前を変更した場合は、元に戻してからやり直してください。このまま保存場所を変更するには、もう一度「移動する」を押してください。アセット{missing}件の登録情報は残りますが、ファイルは移動されません。"
                    : $"ファイルが見つからないアセットが{missing}件あります。外付けドライブなどに保存している場合は、接続されているか確認してください。見つからないファイルを除いて移動するには、もう一度「移動する」を押してください。";
                return;
            }
            _log.Info($"Moving the storage folder. from=\"{Current}\" to=\"{Target}\"");
            _oldFolder = Current;
            _moved = await _library.MoveFilesAsync(Target, new Progress<MoveProgress>(p => (Percent, Progress) = (p.Percent, $"ファイルをコピーしています… {p.FileName}")), cts.Token, _allowMissing);
            Current = _library.Files.Folder;
            _log.Info($"Storage folder changed. path=\"{Current}\" files={_moved.Count}");
            Target = "";
            if (_moved.Count == 0) _closed("保存場所を変更しました！");
            else IsAskingDelete = true;
        }
        catch (OperationCanceledException)
        {
            _log.Info("Storage move canceled.");
            Error = "キャンセルしました。保存場所は変わっていません。";
        }
        catch (Exception ex) when (ex is LibraryException or SqliteException or IOException or UnauthorizedAccessException)
        {
            _log.Error("Failed to move the storage folder.", ex);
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
            _log.Info($"Old files deleted. path=\"{_oldFolder}\" left={left}");
            _closed(left == 0 ? "保存場所を変更し、元のファイルを削除しました！" : $"保存場所を変更しました。コピー後に変更されたファイル{left}件は元の場所に残っています。");
        }
        catch (LibraryException ex)
        {
            _log.Error("Failed to delete the old files.", ex);
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Progress = "";
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void KeepOld()
    {
        _log.Info($"Old files kept. path=\"{_oldFolder}\"");
        _closed($"保存場所を変更しました！ 元のファイルは次の場所に残っています: {_oldFolder}");
    }

    /// <summary>移動中なら中止し、そうでなければ閉じる。</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _running?.Cancel();
        else _closed("");
    }
}
