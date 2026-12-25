using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using AvatarAssetLoader.Core;

namespace AvatarAssetLoader.Core.Tests;

public sealed class UpdateTests : TempFolder
{
    private const string Base = "0123456789abcdef";
    private static readonly byte[] Setup = [1, 2, 3, 4, 5];
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Setup)).ToLowerInvariant();

    private static AppVersion V(string text) => AppVersion.Parse(text)!;
    private static string Url(string v) => $"{Updater.ReleasesUrl}/download/v{v}/AvatarAssetLoader-v{v}-setup-offline.exe";
    private static object Item(string v) => new { version = v, url = Url(v), sha256 = Hash };
    private static string Json(object? stable, object? pre) => JsonSerializer.Serialize(new { stable, pre });
    private Updater Create(Func<HttpResponseMessage> respond) => new(Root, Base, new Handler(respond)) { StallTimeout = TimeSpan.FromMilliseconds(300) };
    private Updater Create(string json) => Create(() => new(HttpStatusCode.OK) { Content = new StringContent(json) });

    [Fact]
    public void 番号を新しさで比べる()
    {
        string[] order = ["0.6.0", "0.7.0-beta.9", "0.7.0-pre.2", "0.7.0-pre.10", "0.7.0", "0.7.1", "0.10.0", "1.0.0"];
        Assert.Equal(order, order.Reverse().Select(V).Order().Select(x => x.ToString()));
    }

    [Theory]
    [InlineData("不明")]
    [InlineData("1.0")]
    [InlineData("0.7.0-dev")]
    [InlineData("v0.7.0")]
    [InlineData("0.7.0\n")]
    [InlineData(null)]
    public void 読めない番号はnullにする(string? text) => Assert.Null(AppVersion.Parse(text));

    [Theory]
    [InlineData("0.7.0", "0.7.0", "0.8.0-pre.1", null)] // 正式版にはpre版を知らせない
    [InlineData("0.7.0", "0.8.0", "0.8.0-pre.1", "0.8.0")]
    [InlineData("0.7.0-pre.1", null, "0.7.0-pre.2", "0.7.0-pre.2")]
    [InlineData("0.7.0-pre.2", "0.7.0", "0.7.0-pre.2", "0.7.0")]
    [InlineData("0.8.0-pre.1", "0.7.0", "0.8.0-pre.1", null)] // 古い正式版へは戻さない
    public async Task 使っている版に合うものを返す(string current, string? stable, string? pre, string? expected)
    {
        using var updater = Create(Json(stable is null ? null : Item(stable), pre is null ? null : Item(pre)));
        Assert.Equal(expected, (await updater.CheckAsync(V(current)))?.Version.ToString());
    }

    [Theory]
    [InlineData(Base, false, true)]
    [InlineData(Base, true, false)]
    [InlineData("ffffffffffffffff", false, false)]
    public async Task 土台が同じなら軽い更新を使う(string latestBase, bool useFull, bool expected)
    {
        var small = new { @base = latestBase, url = $"{Updater.ReleasesUrl}/download/v0.8.0/AvatarAssetLoader-v0.8.0-update-{latestBase}.exe", sha256 = Hash };
        using var updater = Create(Json(new { version = "0.8.0", url = Url("0.8.0"), sha256 = Hash, update = small }, null));
        updater.UseFull = useFull;
        Assert.Equal(expected ? small.url : Url("0.8.0"), (await updater.CheckAsync(V("0.7.0")))!.Url);
    }

    [Fact]
    public async Task 軽い更新でも決まった場所以外は受け付けない()
    {
        var small = new { @base = Base, url = "https://example.com/a.exe", sha256 = Hash };
        using var updater = Create(Json(new { version = "0.8.0", url = Url("0.8.0"), sha256 = Hash, update = small }, null));
        await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(V("0.7.0")));
    }

    [Fact]
    public void 土台の番号を読む()
    {
        Assert.Null(Updater.ReadBaseId(Root));
        File.WriteAllText(Path.Combine(Root, "base.txt"), $"{Base}\na.dll\n");
        Assert.Equal(Base, Updater.ReadBaseId(Root));
    }

    [Fact]
    public async Task 決まった場所以外のファイルは受け付けない()
    {
        foreach (var url in new[] { "https://example.com/a.exe", Url("0.8.0").Replace("https", "http"), Url("0.7.9") })
        {
            using var updater = Create(Json(new { version = "0.8.0", url, sha256 = Hash }, null));
            await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(V("0.7.0")));
        }
    }

    [Theory]
    [InlineData("{}x")]
    [InlineData("[]")]
    [InlineData("""{"stable":{"version":"0.8.0"}}""")]
    [InlineData("""{"stable":{"version":1}}""")]
    public async Task 壊れた情報は理由を付けて断る(string json)
    {
        using var updater = Create(json);
        await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(V("0.7.0")));
    }

    [Fact]
    public async Task 公開前とつながらないときは理由を分ける()
    {
        using var missing = Create(() => new(HttpStatusCode.NotFound));
        Assert.Contains("まだ公開されていません", (await Assert.ThrowsAsync<UpdateException>(() => missing.CheckAsync(V("0.7.0")))).Message);
        using var offline = Create(() => throw new HttpRequestException("x"));
        Assert.Contains("インターネット接続", (await Assert.ThrowsAsync<UpdateException>(() => offline.CheckAsync(V("0.7.0")))).Message);
    }

    [Fact]
    public async Task 配布終了時は再確認を案内する()
    {
        using var updater = Create(() => new(HttpStatusCode.NotFound));
        var ex = await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(new(V("0.8.0"), Url("0.8.0"), Hash)));
        Assert.Contains("配布を終了", ex.Message);
        Assert.Empty(Directory.GetFiles(Root));
    }

    [Fact]
    public async Task ダウンロードして中身を確かめる()
    {
        using var updater = Create(() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Setup) });
        var path = await updater.DownloadAsync(new(V("0.8.0"), Url("0.8.0"), Hash.ToUpperInvariant()));
        Assert.Equal(Setup, File.ReadAllBytes(path));
        Assert.Equal(".exe", Path.GetExtension(path));

        File.WriteAllText(Path.Combine(Root, "setup.log"), "x");
        updater.Clean();
        Assert.Equal(["setup.log"], Directory.GetFiles(Root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task 中身が違えば残さない()
    {
        using var updater = Create(() => new(HttpStatusCode.OK) { Content = new ByteArrayContent([9]) });
        await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(new(V("0.8.0"), Url("0.8.0"), Hash)));
        Assert.Empty(Directory.GetFiles(Root));
    }

    [Fact]
    public async Task 途中で止まれば失敗にし取り消しは取り消しのまま伝える()
    {
        using var cancel = new CancellationTokenSource();
        Action? onRead = null;
        using var updater = Create(() => new(HttpStatusCode.OK) { Content = new StreamContent(new StuckStream(onRead)) });
        var update = new UpdateInfo(V("0.8.0"), Url("0.8.0"), Hash);
        await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(update));
        // 2回目は読み込み開始時に取り消す。タイマーの実行順には依存しない。
        onRead = cancel.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.DownloadAsync(update, ct: cancel.Token));
        Assert.Empty(Directory.GetFiles(Root));
    }

    [Fact]
    public void 確かめるのは1日に1回()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 24, 0, 30, 0, DateTimeKind.Local));
        var settings = new UpdateSettings();
        Assert.True(settings.IsDue(now));
        settings.LastChecked = now;
        Assert.False(settings.IsDue(now.AddHours(23)));
        Assert.True(settings.IsDue(now.AddHours(24)));
        Assert.True(settings.IsDue(now.AddHours(-1)));
        settings.CheckOnStartup = false;
        Assert.False(settings.IsDue(now.AddDays(5)));
    }

    [Fact]
    public void 設定を保存し壊れていれば通信しない()
    {
        var path = Path.Combine(Root, "update.json");
        new UpdateSettings { LastVersion = "0.7.0", Pending = "0.8.0" }.Save(path);
        var loaded = UpdateSettings.Load(path);
        Assert.True(loaded.CheckOnStartup);
        Assert.Equal(("0.7.0", "0.8.0"), (loaded.LastVersion, loaded.Pending));
        File.WriteAllText(path, "{");
        Assert.False(UpdateSettings.Load(path).CheckOnStartup);
    }

    [Theory]
    [InlineData("0.7.0-pre.1", "0.7.0-pre.2", "c")]
    [InlineData("0.6.0", "0.8.0", "a,b,c")]
    [InlineData("0.7.0", "0.8.0-pre.1", "a,b")]
    [InlineData(null, "0.8.0", "a,b")]
    [InlineData("0.8.0", "0.9.0", "")]
    public void 前の版からの更新内容を読む(string? previous, string current, string expected)
    {
        const string text = "# 記録\r\n\r\n## v0.8.0（準備中）\r\n\r\n- 開発者向け\r\n\r\n### 更新内容\r\n\r\n- a\r\n- b\r\n\r\n## v0.7.0\n\n### 更新内容\n\n- c\n\n### 他\n\n- x\n\n## v0.6.0\n\n### 更新内容\n\n- d\n";
        Assert.Equal(expected, string.Join(',', ReleaseNotes.Read(text, AppVersion.Parse(previous), V(current))));
    }

    [Theory]
    [InlineData("0.7.0")]
    [InlineData("0.8.0-pre.1")]
    public void 今の版の更新内容がアプリに入っている(string version) => Assert.NotEmpty(ReleaseNotes.Read(null, V(version)));

    private sealed class Handler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            try { return Task.FromResult(respond()); }
            catch (Exception ex) { return Task.FromException<HttpResponseMessage>(ex); }
        }
    }

    private sealed class StuckStream(Action? onRead) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            onRead?.Invoke();
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }
}
