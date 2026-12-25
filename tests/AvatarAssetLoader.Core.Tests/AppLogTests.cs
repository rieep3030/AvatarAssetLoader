using AvatarAssetLoader.Core.Library;

namespace AvatarAssetLoader.Core.Tests;

public sealed class AppLogTests : TempFolder
{
    /// <summary>日本時間の2026年12月24日21時4分10秒で止まった時計。</summary>
    private sealed class Clock(string zone = "Asia/Tokyo") : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 24, 12, 4, 10, 482, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone(zone, TimeSpan.FromHours(9), null, null);
    }

    private string Logs => Path.Combine(Root, "logs");

    [Fact]
    public void 日時と地域を付けて日ごとのファイルに残る()
    {
        var log = new AppLog(Root, new Clock());
        log.Info("App started.");
        log.Warning("BOOTH lookup failed.", new IOException("offline"));
        Assert.Equal(
            ["2026-12-24 21:04:10.482 +09:00 [Asia/Tokyo] INFO  App started.", "2026-12-24 21:04:10.482 +09:00 [Asia/Tokyo] WARN  BOOTH lookup failed. System.IO.IOException: offline"],
            File.ReadAllLines(Path.Combine(Logs, "2026-12-24.log")));
        Assert.Equal(2, log.Entries.Count);
    }

    [Fact]
    public void Windowsの地域の名前を直す()
    {
        var log = new AppLog(Root, new Clock("Tokyo Standard Time"));
        log.Info("App started.");
        Assert.Equal("Asia/Tokyo", log.Entries.Single().Zone);
    }

    [Fact]
    public void アプリの例外は日本語の文を除き_原因と場所を残す()
    {
        var log = new AppLog(Root, new Clock());
        try
        {
            throw new LibraryException("取り込めませんでした。", new IOException("disk full"));
        }
        catch (LibraryException ex)
        {
            log.Error("Failed.", new AggregateException(ex));
        }
        var text = log.Entries.Single().Text;
        Assert.DoesNotContain("取り込めません", text);
        Assert.Contains("AvatarAssetLoader.Core.Library.LibraryException", text);
        Assert.Contains("System.IO.IOException: disk full", text);
        Assert.Contains(nameof(AppLogTests), text);
    }

    [Fact]
    public void まとめて届いた例外をすべて残す()
    {
        var log = new AppLog(Root, new Clock());
        var all = new AggregateException(new IOException("first"), new AggregateException(new IOException("second"), new IOException("third")));
        log.Error("Failed.", all);
        log.Warning("Failed.", all);
        Assert.All(log.Entries, e => Assert.All(new[] { "first", "second", "third" }, word => Assert.Contains(word, e.Text)));
    }

    [Fact]
    public void 七日を過ぎた記録だけを消す()
    {
        Directory.CreateDirectory(Logs);
        foreach (var name in new[] { "2026-12-16.log", "2026-12-17.log", "2026-12-24.log", "メモ.log", "2026-12-01.txt" }) File.WriteAllText(Path.Combine(Logs, name), "x");
        _ = new AppLog(Root, new Clock());
        Assert.Equal(new[] { "2026-12-01.txt", "2026-12-17.log", "2026-12-24.log", "メモ.log" }.Order(StringComparer.Ordinal), Directory.GetFiles(Logs).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void 重大なエラーがあった日の記録は消さない()
    {
        var log = new AppLog(Root, new Clock());
        log.Info("App started.");
        log.Fatal("Unhandled exception.", new InvalidOperationException("x"));
        File.Move(Path.Combine(Logs, "2026-12-24.log"), Path.Combine(Logs, "2026-12-01.log"));
        log.Error("Failed.", new IOException("x"));
        File.Move(Path.Combine(Logs, "2026-12-24.log"), Path.Combine(Logs, "2026-12-02.log"));

        _ = new AppLog(Root, new Clock());
        Assert.Equal("2026-12-01.log", Path.GetFileName(Directory.GetFiles(Logs).Single()));
        Assert.Contains("App started.", File.ReadAllText(Path.Combine(Logs, "2026-12-01.log")));
    }

    [Fact]
    public void 商品名などの中身で_記録の区切りや重大さを誤らない()
    {
        var log = new AppLog(Root, new Clock());
        log.Info("name=\"衣装 [SALE] FATAL Dress\"");
        log.Warning("name=\"a\r\n2026-12-24 21:04:10.482 +09:00 [Asia/Tokyo] FATAL fake\"", new IOException("b\nc"));
        var file = Path.Combine(Logs, "2026-12-24.log");
        Assert.Equal(2, File.ReadAllLines(file).Length);
        File.Move(file, Path.Combine(Logs, "2026-12-01.log"));

        _ = new AppLog(Root, new Clock());
        Assert.Empty(Directory.GetFiles(Logs));
    }

    [Fact]
    public void 画面用の記録は千件まで()
    {
        var log = new AppLog(Root);
        for (var i = 0; i <= 1000; i++) log.Info($"{i}");
        Assert.Equal(1000, log.Entries.Count);
        Assert.Equal("1", log.Entries[0].Text);
    }

    [Fact]
    public void 書き込めなくても止まらない()
    {
        File.WriteAllText(Logs, "フォルダと同じ名前のファイル");
        var log = new AppLog(Root);
        log.Error("Failed.", new IOException("in use"));
        Assert.Contains("in use", log.Entries.Single().Text);
    }
}
