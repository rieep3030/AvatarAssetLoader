using System.Windows.Input;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Booth;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvatarAssetLoader.ViewModels;

/// <summary>設定画面。変えた項目はすぐに保存する。</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly string[] Modes = ["system", "light", "dark"]; // 画面の選択肢と同じ順

    private readonly string _boothSettingsPath;
    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly Action _closed;
    private bool _isReverting;

    /// <summary>左の欄で選んでいる項目。0は設定、1は統計情報、2はデバッグログ、3はアプリの詳細。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage), nameof(IsStatsPage), nameof(IsLogPage), nameof(IsAboutPage))]
    private int _selectedPage;

    [ObservableProperty] private string _storageFolder;
    [ObservableProperty] private bool _useBooth;
    [ObservableProperty] private bool _compressImages;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _linkError = "";

    public SettingsViewModel(ThemeViewModel theme, ImportViewModel import, StatsViewModel stats, LogViewModel log, UpdateViewModel update, IShell shell, AppLog appLog, string boothSettingsPath, string storageFolder, ICommand openStorage, ICommand openReset, Action closed)
    {
        (Theme, Import, Stats, Log, Update, _shell, _log, _boothSettingsPath, _storageFolder, OpenStorageCommand, OpenResetCommand, _closed) = (theme, import, stats, log, update, shell, appLog, boothSettingsPath, storageFolder, openStorage, openReset, closed);
        try
        {
            var booth = BoothSettings.Load(boothSettingsPath);
            (_useBooth, _compressImages) = (booth.Enabled, booth.CompressImages);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("Failed to read the BOOTH settings.", ex);
            _error = $"BOOTHの設定を読み取れませんでした。{ex.Message}"; // ほかの設定は使えるため、画面は開く
        }
        Update.CheckOnStartupSaved += ShowError;
    }

    public ThemeViewModel Theme { get; }
    public ImportViewModel Import { get; }
    public StatsViewModel Stats { get; }
    public LogViewModel Log { get; }
    public UpdateViewModel Update { get; }
    public ICommand OpenStorageCommand { get; }
    public ICommand OpenResetCommand { get; }

    public bool IsSettingsPage => SelectedPage == 0;
    public bool IsStatsPage => SelectedPage == 1;
    public bool IsLogPage => SelectedPage == 2;
    public bool IsAboutPage => SelectedPage == 3;

    public int ModeIndex
    {
        get => Array.IndexOf(Modes, Theme.Mode);
        set { if (value >= 0) Theme.Mode = Modes[value]; } // 画面を閉じるとき、選択なしの-1が届くことがある
    }

    public string Version { get; } = App.Version;

    public static readonly Uri Repository = new("https://github.com/rieep3030/AvatarAssetLoader");
    public static readonly Uri Contributor = new("https://github.com/rieep3030");

    public void Dispose()
    {
        Stats.Cancel();
        Update.CheckOnStartupSaved -= ShowError;
    }

    private void ShowError(string error) => Error = error;

    partial void OnSelectedPageChanged(int value)
    {
        if (IsStatsPage) _ = Stats.LoadAsync();
        else Stats.Cancel();
    }

    partial void OnUseBoothChanged(bool value) => SaveBooth(s => s.Enabled = value, () => UseBooth = !value);
    partial void OnCompressImagesChanged(bool value) => SaveBooth(s => s.CompressImages = value, () => CompressImages = !value);

    private void SaveBooth(Action<BoothSettings> change, Action revert)
    {
        if (_isReverting) return;
        Error = "";
        try
        {
            var settings = BoothSettings.Load(_boothSettingsPath);
            change(settings);
            settings.Save(_boothSettingsPath);
            // 画面を開いたときに読み取れていなければ、もう片方の表示が実際の値と違う
            _isReverting = true;
            (UseBooth, CompressImages) = (settings.Enabled, settings.CompressImages);
            _isReverting = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("Failed to save the BOOTH settings.", ex);
            Error = $"設定を保存できませんでした。{ex.Message}";
            // 切り替えの途中で戻しても、画面には反映されない
            Dispatcher.UIThread.Post(() =>
            {
                _isReverting = true;
                revert();
                _isReverting = false;
            });
        }
    }

    [RelayCommand]
    private async Task OpenStorageFolder()
    {
        Error = "";
        if (!Directory.Exists(StorageFolder)) Error = "保存先のフォルダが見つかりません。保存先が外付けドライブの場合は接続状況を確認してください。";
        else if (!await _shell.OpenFolderAsync(StorageFolder)) Error = "フォルダを開けませんでした。";
    }

    [RelayCommand]
    private async Task OpenLink(Uri url) => LinkError = await _shell.OpenUrlAsync(url) ? "" : "ブラウザを開けませんでした。";

    [RelayCommand] private void Close() => _closed();
}
