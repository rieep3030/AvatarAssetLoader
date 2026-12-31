namespace AvatarAssetLoader.Core.Tests;

public sealed class WindowSettingsTests : TempFolder
{
    private static readonly ScreenArea Main = new(0, 0, 1920, 1040, 1);
    private static readonly ScreenArea Right = new(1920, 0, 2560, 1400, 1.5);
    private static readonly WindowSettings Saved = new() { X = 100, Y = 80, Width = 1240, Height = 780 };

    [Fact]
    public void 保存した内容を読み戻せる()
    {
        var path = Path.Combine(Root, "data", "window.json");
        var saved = new WindowSettings { X = -8, Y = 40, Width = 1100.5, Height = 700, Maximized = true, AvatarHeight = 320.5 };
        saved.Save(path);
        Assert.Equal(saved, WindowSettings.Load(path));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"X":1,"Y":1,"Width":-5,"Height":700}""")]
    [InlineData("""{"X":1,"Y":1,"Width":1000,"Height":999999}""")]
    public void 読めない記録は使わない(string json)
    {
        var path = Path.Combine(Root, "window.json");
        Assert.Null(WindowSettings.Load(path));
        File.WriteAllText(path, json);
        Assert.Null(WindowSettings.Load(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(""","AvatarHeight":-1""")]
    [InlineData(""","AvatarHeight":999999""")]
    public void 対応アバターの欄の高さがないか使えなくても_位置と大きさは使う(string avatarHeight)
    {
        var path = Path.Combine(Root, "window.json");
        File.WriteAllText(path, $$"""{"X":100,"Y":80,"Width":1240,"Height":780{{avatarHeight}}}""");
        Assert.Equal(Saved, WindowSettings.Load(path));
    }

    [Theory]
    [InlineData(100, 80)]
    [InlineData(-8, 0)] // 画面の左半分に並べたとき。枠の分だけ外に出る
    [InlineData(1800, 900)] // 端に寄せて、一部だけ見せている
    [InlineData(2500, 200)] // 右の画面
    public void つかめる場所なら位置も大きさも変えない(int x, int y)
    {
        var saved = Saved with { X = x, Y = y };
        Assert.Equal(saved, saved.Fit([Main, Right], Main));
    }

    [Theory]
    [InlineData(2500, 200)] // 右の画面を外した
    [InlineData(-1230, 100)] // 端がわずかに見えるだけ
    [InlineData(100, 1035)] // タイトルバーがタスクバーに隠れる
    [InlineData(100, -300)] // タイトルバーが上に出ている
    public void つかめない場所なら大きさを保って中央に置く(int x, int y)
    {
        var fitted = (Saved with { X = x, Y = y, Maximized = true }).Fit([Main], Main);
        Assert.Equal(new WindowSettings { X = 340, Y = 114, Width = 1240, Height = 780, Maximized = true }, fitted);
    }

    [Theory]
    [InlineData(1920, 1032, 1.5, 100, 80, 100, 0, 1240, 656)] // フルHDの150%。高さだけ収まらない
    [InlineData(1366, 728, 1, 20, 10, 20, 0, 1240, 696)]
    [InlineData(1200, 1040, 1, 50, 80, 0, 80, 1200, 780)] // 幅だけ収まらない
    public void つかめる場所でも画面より大きければ縮める(int width, int height, double scale, int x, int y, int newX, int newY, double newWidth, double newHeight)
    {
        var screen = new ScreenArea(0, 0, width, height, scale);
        Assert.Equal(Saved with { X = newX, Y = newY, Width = newWidth, Height = newHeight }, (Saved with { X = x, Y = y }).Fit([screen], screen));
    }

    [Fact]
    public void 二つの画面にまたがるときは_広く重なる画面の大きさで決める()
    {
        var big = new ScreenArea(1920, 0, 2560, 1400, 1);
        var saved = new WindowSettings { X = 1800, Y = 0, Width = 2300, Height = 1300 };
        Assert.Equal(saved, saved.Fit([Main, big], Main));
        Assert.Equal(saved, saved.Fit([big, Main], Main));
    }

    [Fact]
    public void 最初の大きさが画面に収まらなければ縮めて中央に置く()
    {
        Assert.Null(WindowSettings.Shrink(1240, 780, Main));
        Assert.Equal(new WindowSettings { X = 30, Y = 0, Width = 1240, Height = 656 }, WindowSettings.Shrink(1240, 780, new ScreenArea(0, 0, 1920, 1032, 1.5)));
    }

    [Fact]
    public void 中央に置くとき画面より大きければ縮める()
    {
        var small = new ScreenArea(0, 0, 1800, 1200, 1.5);
        var fitted = (Saved with { X = 5000 }).Fit([small], small);
        Assert.Equal((0, 0, 1200d, 768d), (fitted.X, fitted.Y, fitted.Width, fitted.Height));
    }
}
