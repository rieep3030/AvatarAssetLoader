using AvatarAssetLoader.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvatarAssetLoader.ViewModels;

/// <param name="light">明るい表示での色。</param>
/// <param name="dark">暗い表示での色。</param>
/// <param name="text">この色の上に置く文字の色。</param>
public sealed partial class ThemeColor(string key, string name, string light, string dark, string text = "#FFFFFF") : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public Color Light { get; } = Color.Parse(light);
    public Color Dark { get; } = Color.Parse(dark);
    public IBrush Text { get; } = Brush.Parse(text);
    public IBrush Swatch { get; } = Brush.Parse(light);

    [ObservableProperty] private bool _isSelected;
}

/// <summary>テーマ色と、明るさと並び順の選択。</summary>
public sealed partial class ThemeViewModel : ObservableObject
{
    // 色の上の文字を置き換える部品。桜色は明るく、白い文字では読めないため
    private static readonly string[] TextKeys =
    [
        "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed",
        "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed",
        "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
        "RadioButtonCheckGlyphFill", "RadioButtonCheckGlyphFillPointerOver", "RadioButtonCheckGlyphFillPressed",
        "SelectedText", // 入力欄で選択中の文字（App.axaml）
    ];

    private readonly string _settingsPath;
    private readonly AppearanceSettings _settings;
    private ResourceDictionary? _texts;

    public ThemeViewModel(string settingsPath)
    {
        _settingsPath = settingsPath;
        _settings = AppearanceSettings.Load(settingsPath);
        Apply(Colors.FirstOrDefault(c => c.Key == _settings.Accent) ?? Colors[0]);
        ApplyMode();
    }

    /// <summary>先頭が既定。</summary>
    public IReadOnlyList<ThemeColor> Colors { get; } =
    [
        new("blue", "青", "#0067C0", "#0F78D4"),
        new("green", "緑", "#0B766C", "#12857A"),
        new("red", "赤", "#C42B3A", "#CF3A48"),
        new("sakura", "桜", "#F4A9C0", "#F4A9C0", "#3A1622"),
        new("purple", "紫", "#6B4FB3", "#7A5FC4"),
        new("orange", "オレンジ", "#D45500", "#D45500"),
    ];

    [RelayCommand]
    private void Select(ThemeColor color)
    {
        Apply(color);
        _settings.Accent = color.Key;
        Save();
    }

    /// <summary>light・dark・system（Windowsの設定に従う）のいずれか。</summary>
    public string Mode
    {
        get => _settings.Mode is "light" or "dark" ? _settings.Mode : "system";
        set
        {
            if (value == Mode) return;
            _settings.Mode = value;
            OnPropertyChanged();
            ApplyMode();
            Save();
        }
    }

    /// <summary>一覧の並び順。見た目の設定と同じファイルに残す。</summary>
    public string Sort
    {
        get => _settings.Sort;
        set
        {
            _settings.Sort = value;
            Save();
        }
    }

    private void ApplyMode()
    {
        if (Application.Current is { } app) app.RequestedThemeVariant = Mode switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    private void Save()
    {
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存できなくても、今回の起動中は選んだ見た目で使える
        }
    }

    private void Apply(ThemeColor color)
    {
        foreach (var c in Colors) c.IsSelected = c == color;
        if (Application.Current is not { } app) return;
        var palettes = app.Styles.OfType<FluentTheme>().Single().Palettes;
        palettes[ThemeVariant.Light].Accent = color.Light;
        palettes[ThemeVariant.Dark].Accent = color.Dark;
        // 1つ入れるたびに画面全体へ知らせが回るため、変わるときだけ、まとめて差し替える
        if (Equals(_texts?[TextKeys[0]], color.Text)) return;
        var texts = new ResourceDictionary();
        foreach (var key in TextKeys) texts[key] = color.Text;
        var merged = app.Resources.MergedDictionaries;
        if (_texts is null) merged.Add(texts);
        else merged[merged.IndexOf(_texts)] = texts;
        _texts = texts;
    }
}
