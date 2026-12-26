using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Library;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvatarAssetLoader.ViewModels;

/// <summary>アプリを初めて起動したときの状態に戻す前の確認。</summary>
public sealed partial class ResetViewModel : ObservableObject
{
    private const string Word = "reset";

    private readonly string _dataFolder;
    private readonly AssetLibrary _library;
    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly Action _closed;

    [ObservableProperty] private bool _deleteFiles;
    [ObservableProperty] private string _filesText = "アセットのファイルも削除する";
    [ObservableProperty] private string _error = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand))]
    private string _confirmation = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand), nameof(CancelCommand))]
    private bool _isBusy;

    public ResetViewModel(string dataFolder, AssetLibrary library, IShell shell, AppLog log, Action closed)
    {
        (_dataFolder, _library, _shell, _log, _closed) = (dataFolder, library, shell, log, closed);
        LibraryText = $"・アセット{library.Store.GetAssets().Count}件の登録情報、カテゴリ、対応アバター";
        _ = LoadSizeAsync();
    }

    public string LibraryText { get; }
    public bool IsNotBusy => !IsBusy;
    private bool CanReset => !IsBusy && Confirmation.Trim().Equals(Word, StringComparison.OrdinalIgnoreCase);

    private async Task LoadSizeAsync()
    {
        try
        {
            var folder = _library.Files.Folder;
            FilesText += $"（{FileSize.Format(await Task.Run(() => AssetFolderMover.GetSize(folder)))}）";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 容量が分からなくても、削除はできる
        }
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    private async Task Reset()
    {
        IsBusy = true;
        Error = "";
        _log.Info($"Reset started. deleteFiles={DeleteFiles}");
        try
        {
            await LibraryReset.StartAsync(_dataFolder, _library, DeleteFiles);
            _shell.Restart();
        }
        catch (LibraryException ex)
        {
            _log.Error("Failed to reset.", ex);
            Error = ex.Message;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private void Cancel() => _closed();
}
