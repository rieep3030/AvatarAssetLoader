namespace AssetLoader.Core.Tests;

public sealed class AppearanceTests : TempFolder
{
    private string Settings => Path.Combine(Root, "data", "appearance.json");

    [Fact]
    public void 選んだ色が残る()
    {
        Assert.Equal("blue", AppearanceSettings.Load(Settings).Accent);
        new AppearanceSettings { Accent = "sakura" }.Save(Settings);
        Assert.Equal("sakura", AppearanceSettings.Load(Settings).Accent);
    }

    [Fact]
    public void 選んだ明るさが残り_前の版の設定ではWindowsに従う()
    {
        new AppearanceSettings { Accent = "red", Mode = "dark" }.Save(Settings);
        Assert.Equal("dark", AppearanceSettings.Load(Settings).Mode);

        File.WriteAllText(Settings, """{"Accent":"red"}""");
        var old = AppearanceSettings.Load(Settings);
        Assert.Equal(("red", "system"), (old.Accent, old.Mode));
    }

    [Fact]
    public void 壊れていれば既定に戻す()
    {
        new AppearanceSettings().Save(Settings);
        File.WriteAllText(Settings, "{");
        Assert.Equal("blue", AppearanceSettings.Load(Settings).Accent);
    }
}
