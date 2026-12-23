using System.Reflection;
using System.Windows.Input;
using AssetLoader.Core.Booth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

/// <summary>設定画面。変えた項目はすぐに保存する。</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly string _boothSettingsPath;
    private readonly Action _closed;

    [ObservableProperty] private string _storageFolder;
    [ObservableProperty] private bool _useBooth;
    [ObservableProperty] private string _error = "";

    public SettingsViewModel(ThemeViewModel theme, ImportViewModel import, string boothSettingsPath, string storageFolder, ICommand openStorage, Action closed)
    {
        (Theme, Import, _boothSettingsPath, _storageFolder, OpenStorageCommand, _closed) = (theme, import, boothSettingsPath, storageFolder, openStorage, closed);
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
    public ICommand OpenStorageCommand { get; }

    // 選択ボタンは、選ばれた側だけがtrueを書き込む
    public bool IsSystem { get => Theme.Mode == "system"; set { if (value) Theme.Mode = "system"; } }
    public bool IsLight { get => Theme.Mode == "light"; set { if (value) Theme.Mode = "light"; } }
    public bool IsDark { get => Theme.Mode == "dark"; set { if (value) Theme.Mode = "dark"; } }

    /// <summary>リリース時に付けた番号。後ろに付くコミットの番号は除く。</summary>
    public string Version { get; } = "AssetLoader　" +
        (typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "不明");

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
