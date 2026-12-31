using System.Text.Json;

namespace AvatarAssetLoader.Core;

/// <summary>画面の、タスクバーを除いた範囲（ピクセル）と拡大率。</summary>
public readonly record struct ScreenArea(int X, int Y, int Width, int Height, double Scale);

/// <summary>前に閉じたときの、ウィンドウの位置と大きさ。最大化していたときは、最大化する前の値。</summary>
public sealed record WindowSettings
{
    private const int TitleBarHeight = 32;
    private const int VisibleWidth = 100;
    private const int Tolerance = 10; // 画面の端に並べたときなどの、枠の分の違い

    /// <summary>左上の位置（ピクセル）。</summary>
    public int X { get; init; }
    public int Y { get; init; }

    /// <summary>枠を除いた大きさ。拡大率をかける前の値。</summary>
    public double Width { get; init; }
    public double Height { get; init; }
    public bool Maximized { get; init; }

    /// <summary>左の欄の、対応アバターの欄の高さ。変えていなければnull。</summary>
    public double? AvatarHeight { get; init; }

    /// <summary>記録がないか、読めない場合はnull。最初の位置で開けばよく、起動を止めないため。</summary>
    public static WindowSettings? Load(string filePath)
    {
        try
        {
            var settings = File.Exists(filePath) ? JsonSerializer.Deserialize<WindowSettings>(File.ReadAllText(filePath)) : null;
            if (settings is not { Width: > 0 and < 30000, Height: > 0 and < 30000 }) return null;
            return settings.AvatarHeight is null or (> 0 and < 30000) ? settings : settings with { AvatarHeight = null };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var working = filePath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(this));
        File.Move(working, filePath, overwrite: true);
    }

    /// <summary>
    /// 今の画面で開く位置と大きさ。タイトルバーをつかめる場所ならそのまま返す。ただし、置いてある画面より大きければ縮める。
    /// つかめなければ、メインの画面に収まる大きさで中央に置く。
    /// </summary>
    public WindowSettings Fit(IReadOnlyList<ScreenArea> screens, ScreenArea main)
    {
        // 2つの画面にまたがっていれば、広く重なるほうを置いてある画面とみなす
        if (screens.Where(CanGrab).OrderByDescending(Overlap).Select(s => (ScreenArea?)s).FirstOrDefault() is { } screen)
        {
            var (maxWidth, maxHeight) = Largest(screen);
            var (isWide, isTall) = (Width > maxWidth + Tolerance, Height > maxHeight + Tolerance);
            // はみ出す向きだけを画面いっぱいにする。端に寄せて一部だけ見せているものは、そのままにする
            return this with { X = isWide ? screen.X : X, Y = isTall ? screen.Y : Y, Width = isWide ? maxWidth : Width, Height = isTall ? maxHeight : Height };
        }
        return Center(main);
    }

    /// <summary>最初に開く大きさが画面に収まらないときの、縮めた大きさと位置。収まればnull。</summary>
    public static WindowSettings? Shrink(double width, double height, ScreenArea main)
    {
        var (maxWidth, maxHeight) = Largest(main);
        return width <= maxWidth && height <= maxHeight ? null : new WindowSettings { Width = width, Height = height }.Center(main);
    }

    private static (double Width, double Height) Largest(ScreenArea screen) => (screen.Width / screen.Scale, screen.Height / screen.Scale - TitleBarHeight);

    private WindowSettings Center(ScreenArea main)
    {
        var (maxWidth, maxHeight) = Largest(main);
        var (width, height) = (Math.Min(Width, maxWidth), Math.Min(Height, maxHeight));
        return this with
        {
            X = main.X + (int)((main.Width - width * main.Scale) / 2),
            Y = main.Y + (int)((main.Height - (height + TitleBarHeight) * main.Scale) / 2),
            Width = width,
            Height = height,
        };
    }

    private double Overlap(ScreenArea screen) =>
        Math.Max(0, Math.Min(X + Width * screen.Scale, screen.X + screen.Width) - Math.Max(X, screen.X))
        * Math.Max(0, Math.Min(Y + Height * screen.Scale, screen.Y + screen.Height) - Math.Max(Y, screen.Y));

    // 幅の一部が画面に入り、タイトルバーの高さの半分以上が見えていれば、つかんで動かせる
    private bool CanGrab(ScreenArea screen)
    {
        var width = Math.Min(X + Width * screen.Scale, screen.X + screen.Width) - Math.Max(X, screen.X);
        var bar = TitleBarHeight * screen.Scale;
        var height = Math.Min(Y + bar, screen.Y + screen.Height) - Math.Max(Y, screen.Y);
        return width >= VisibleWidth * screen.Scale && height >= bar / 2;
    }
}
