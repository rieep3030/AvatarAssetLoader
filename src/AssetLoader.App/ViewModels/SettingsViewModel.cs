using System.Windows.Input;
using AssetLoader.Core.Booth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

/// <summary>設定画面。変えた項目はすぐに保存する。</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly string[] Modes = ["system", "light", "dark"]; // 画面の選択肢と同じ順

    private readonly string _boothSettingsPath;
    private readonly Action _closed;

    /// <summary>左の欄で選んでいる項目。0は設定、1は統計情報、2はデバッグログ。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage), nameof(IsStatsPage), nameof(IsLogPage))]
    private int _selectedPage;

    [ObservableProperty] private string _storageFolder;
    [ObservableProperty] private bool _useBooth;
    [ObservableProperty] private string _error = "";

    public SettingsViewModel(ThemeViewModel theme, ImportViewModel import, StatsViewModel stats, LogViewModel log, string boothSettingsPath, string storageFolder, ICommand openStorage, Action closed)
    {
        (Theme, Import, Stats, Log, _boothSettingsPath, _storageFolder, OpenStorageCommand, _closed) = (theme, import, stats, log, boothSettingsPath, storageFolder, openStorage, closed);
        try
        {
            _useBooth = BoothSettings.Load(boothSettingsPath).Enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _error = $"BOOTHの設定を読み取れませんでした。{ex.Message}"; // ほかの設定は使えるため、画面は開く
        }
    }

    public ThemeViewModel Theme { get; }
    public ImportViewModel Import { get; }
    public StatsViewModel Stats { get; }
    public LogViewModel Log { get; }
    public ICommand OpenStorageCommand { get; }

    public bool IsSettingsPage => SelectedPage == 0;
    public bool IsStatsPage => SelectedPage == 1;
    public bool IsLogPage => SelectedPage == 2;

    public int ModeIndex
    {
        get => Array.IndexOf(Modes, Theme.Mode);
        set { if (value >= 0) Theme.Mode = Modes[value]; } // 画面を閉じるとき、選択なしの-1が届くことがある
    }

    public string Version { get; } = $"AssetLoader　{App.Version}";

    public void Dispose()
    {
        Stats.Cancel();
        Log.Dispose();
    }

    partial void OnSelectedPageChanged(int value)
    {
        if (IsStatsPage) _ = Stats.LoadAsync();
        else Stats.Cancel();
    }

    partial void OnUseBoothChanged(bool value)
    {
        Error = "";
        try
        {
            new BoothSettings { Enabled = value }.Save(_boothSettingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"設定を保存できませんでした。{ex.Message}";
        }
    }

    [RelayCommand] private void Close() => _closed();
}
