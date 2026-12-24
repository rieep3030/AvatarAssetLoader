using AvatarAssetLoader.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvatarAssetLoader.ViewModels;

/// <summary>設定画面のデバッグログ。欄を開いたときと、「更新」を押したときに読み直す。</summary>
public sealed partial class LogViewModel(AppLog log, IShell shell) : ObservableObject
{
    [ObservableProperty] private IReadOnlyList<LogEntry> _entries = log.Entries;
    [ObservableProperty] private string _error = "";

    [RelayCommand]
    private void Refresh() => Entries = log.Entries;

    [RelayCommand]
    private async Task OpenFolder()
    {
        Error = "";
        if (!Directory.Exists(log.Folder)) Error = "ログのファイルは、まだありません。";
        else if (!await shell.OpenFolderAsync(log.Folder)) Error = "フォルダを開けませんでした。";
    }
}
