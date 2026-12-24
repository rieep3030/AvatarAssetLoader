using System.Collections.ObjectModel;
using AssetLoader.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

/// <summary>設定画面のデバッグログ。</summary>
public sealed partial class LogViewModel : ObservableObject, IDisposable
{
    private readonly AppLog _log;
    private readonly IShell _shell;

    [ObservableProperty] private bool _writesFile;
    [ObservableProperty] private string _error = "";

    public LogViewModel(AppLog log, IShell shell)
    {
        (_log, _shell, _writesFile) = (log, shell, log.WritesFile);
        Entries = [.. log.Entries];
        log.Added += OnAdded;
    }

    public ObservableCollection<LogEntry> Entries { get; }

    public void Dispose() => _log.Added -= OnAdded;

    // 記録は別のスレッドからも届く
    private void OnAdded(LogEntry entry) => Dispatcher.UIThread.Post(() =>
    {
        Entries.Add(entry);
        if (Entries.Count > AppLog.MaxEntries) Entries.RemoveAt(0);
    });

    partial void OnWritesFileChanged(bool value)
    {
        Error = "";
        try
        {
            _log.SetWritesFile(value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"設定を保存できませんでした。{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task OpenFolder()
    {
        Error = "";
        if (!Directory.Exists(_log.Folder)) Error = "ログのファイルは、まだありません。";
        else if (!await _shell.OpenFolderAsync(_log.Folder)) Error = "フォルダを開けませんでした。";
    }

    [RelayCommand]
    private void Clear()
    {
        _log.Clear();
        Entries.Clear();
    }
}
