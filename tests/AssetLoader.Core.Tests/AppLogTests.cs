namespace AssetLoader.Core.Tests;

public sealed class AppLogTests : TempFolder
{
    private static readonly DateTime Now = new(2026, 12, 24, 21, 4, 10);
    private string Logs => Path.Combine(Root, "logs");

    [Fact]
    public void 日ごとのファイルに残る()
    {
        var log = new AppLog(Root, () => Now);
        log.Info("起動しました");
        log.Warning("取得できませんでした");
        Assert.Equal(["21:04:10 情報　起動しました", "21:04:10 注意　取得できませんでした"], File.ReadAllLines(Path.Combine(Logs, "2026-12-24.log")));
        Assert.Equal(2, log.Entries.Count);
    }

    [Fact]
    public void ファイルに残さない設定が続き_画面用の記録は残る()
    {
        new AppLog(Root, () => Now).SetWritesFile(false);
        var log = new AppLog(Root, () => Now);
        log.Info("起動しました");
        Assert.False(log.WritesFile);
        Assert.False(Directory.Exists(Logs));
        Assert.Single(log.Entries);
    }

    [Fact]
    public void 設定が壊れていれば残さない()
    {
        File.WriteAllText(Path.Combine(Root, "log.json"), "{");
        Assert.False(new AppLog(Root).WritesFile);
    }

    [Fact]
    public void 七日を過ぎた記録だけを消す()
    {
        Directory.CreateDirectory(Logs);
        foreach (var name in new[] { "2026-12-16.log", "2026-12-17.log", "2026-12-24.log", "メモ.log", "2026-12-01.txt" }) File.WriteAllText(Path.Combine(Logs, name), "x");
        _ = new AppLog(Root, () => Now);
        Assert.Equal(new[] { "2026-12-01.txt", "2026-12-17.log", "2026-12-24.log", "メモ.log" }.Order(StringComparer.Ordinal), Directory.GetFiles(Logs).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void 画面用の記録は千件まで()
    {
        var log = new AppLog(Root);
        log.SetWritesFile(false);
        for (var i = 0; i <= 1000; i++) log.Info($"{i}");
        Assert.Equal(1000, log.Entries.Count);
        Assert.Equal("1", log.Entries[0].Text);
    }

    [Fact]
    public void 書き込めなくても止まらない()
    {
        File.WriteAllText(Logs, "フォルダと同じ名前のファイル");
        var log = new AppLog(Root);
        log.Error(new IOException("使用中です"));
        Assert.Contains("使用中です", log.Entries.Single().Text);
    }
}
