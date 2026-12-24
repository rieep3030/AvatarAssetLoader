using System.Net;
using System.Text;
using AvatarAssetLoader.Core.Booth;

namespace AvatarAssetLoader.Core.Tests;

public sealed class BoothTests : TempFolder
{
    private const string ItemJson = """
        {"id":1234567,"name":"テスト衣装","description":"保存しない説明","shop":{"name":"テストショップ"},
         "category":{"id":209,"name":"3D衣装"},"tags":[{"name":"VRChat"},{"name":"衣装"}],
         "images":[{"original":"https://booth.pximg.net/a.jpg"},{"original":"https://booth.pximg.net/b.jpg"}]}
        """;

    private readonly FakeHandler _handler = new();

    private BoothClient Client(TimeSpan? interval = null) => new(Path.Combine(Root, "booth"), _handler, interval ?? TimeSpan.Zero);

    [Theory]
    [InlineData("1234567", 1234567)]
    [InlineData(" https://booth.pm/ja/items/1234567 ", 1234567)]
    [InlineData("https://booth.pm/items/1234567", 1234567)]
    [InlineData("https://booth.pm/zh-cn/items/1234567?from=x#y", 1234567)]
    [InlineData("https://test-shop.booth.pm/items/1234567", 1234567)]
    [InlineData("booth.pm/ja/items/1234567", 1234567)]
    [InlineData("https://booth.pm/ja/search/abc", null)]
    [InlineData("https://example.com/items/1234567", null)]
    [InlineData("https://notbooth.pm/items/1234567", null)]
    [InlineData("https://booth.pm.example.com/items/1234567", null)]
    [InlineData("file://booth.pm/items/1234567", null)]
    [InlineData("0", null)]
    [InlineData("衣装", null)]
    [InlineData("", null)]
    public void 商品IDかURLからIDを読む(string text, int? expected) => Assert.Equal(expected, BoothLink.ParseId(text));

    [Fact]
    public void 検索語の記号はURLの区切りにならない() =>
        Assert.Equal("https://booth.pm/ja/search/a%2Fb%3F%20%E8%A1%A3", BoothLink.SearchPage(" a/b? 衣 ").AbsoluteUri);

    [Fact]
    public async Task 商品情報を読み取り_2回目は通信しない()
    {
        _handler.Respond = _ => Json(ItemJson);
        using var client = Client();
        var item = await client.GetItemAsync(1234567);

        Assert.Equal(("テスト衣装", "テストショップ", "3D衣装", "https://booth.pximg.net/a.jpg"), (item.Name, item.Shop, item.Category, item.ImageUrl));
        Assert.Equal(["VRChat", "衣装"], item.Tags);
        Assert.Equal("https://booth.pm/ja/items/1234567.json", _handler.Requests.Single().ToString());
        Assert.Equal("AvatarAssetLoader", _handler.UserAgent);

        using var next = Client();
        Assert.Equal("テスト衣装", (await next.GetItemAsync(1234567)).Name);
        Assert.Single(_handler.Requests);
        Assert.DoesNotContain("description", File.ReadAllText(Path.Combine(Root, "booth", "1234567.json")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task 名前以外が欠けていても読める()
    {
        _handler.Respond = _ => Json("""{"name":"名前だけ","shop":null,"images":[],"tags":null}""");
        using var client = Client();
        var item = await client.GetItemAsync(1);
        Assert.Equal(("", "", null), (item.Shop, item.Category, item.ImageUrl));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "見つかりませんでした")]
    [InlineData(HttpStatusCode.TooManyRequests, "制限されています")]
    [InlineData(HttpStatusCode.InternalServerError, "HTTP 500")]
    public async Task 失敗は理由を示し_保存しない(HttpStatusCode status, string expected)
    {
        _handler.Respond = _ => new HttpResponseMessage(status);
        using var client = Client();
        var ex = await Assert.ThrowsAsync<BoothException>(() => client.GetItemAsync(1));
        Assert.Contains(expected, ex.Message);
        Assert.Equal($"HTTP {(int)status}", ex.InnerException?.Message); // ログに残す理由
        Assert.Single(_handler.Requests); // 自動で再試行しない

        _handler.Respond = _ => Json(ItemJson);
        Assert.Equal("テスト衣装", (await client.GetItemAsync(1)).Name);
    }

    [Theory]
    [InlineData("<html></html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    public async Task 形式が変わった場合は読み取れないと伝える(string body)
    {
        _handler.Respond = _ => Json(body);
        using var client = Client();
        Assert.Contains("形式が変わった", (await Assert.ThrowsAsync<BoothException>(() => client.GetItemAsync(1))).Message);
    }

    [Fact]
    public async Task 接続できない場合()
    {
        _handler.Respond = _ => throw new HttpRequestException("x");
        using var client = Client();
        Assert.Contains("接続できませんでした", (await Assert.ThrowsAsync<BoothException>(() => client.GetItemAsync(1))).Message);
    }

    [Fact]
    public async Task 代表画像は1枚だけ取得して保存する()
    {
        _handler.Respond = r => r.Host == "booth.pm" ? Json(ItemJson) : new HttpResponseMessage { Content = new ByteArrayContent([1, 2, 3]) };
        using var client = Client();
        Assert.Null(client.FindImage(1234567));
        var item = await client.GetItemAsync(1234567);
        var path = await client.GetImageAsync(item);
        Assert.Equal(path, await client.GetImageAsync(item));
        Assert.Equal(path, client.FindImage(1234567));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path!));
        Assert.Equal(2, _handler.Requests.Count);
    }

    [Theory]
    [InlineData("https://example.com/a.jpg")]
    [InlineData("http://booth.pximg.net/a.jpg")]
    [InlineData(null)]
    public async Task BOOTHの画像置き場以外へは通信しない(string? url)
    {
        using var client = Client();
        Assert.Null(await client.GetImageAsync(new BoothItem(1, "a", "", "", [], url)));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task 通信の間隔を空ける()
    {
        _handler.Respond = _ => Json(ItemJson);
        using var client = Client(TimeSpan.FromMilliseconds(300));
        await Task.WhenAll(client.GetItemAsync(1), client.GetItemAsync(2), client.GetItemAsync(3));
        Assert.True(_handler.Times[1] - _handler.Times[0] >= TimeSpan.FromMilliseconds(290));
        Assert.True(_handler.Times[2] - _handler.Times[1] >= TimeSpan.FromMilliseconds(290));
        Assert.Equal(TimeSpan.FromSeconds(3), BoothClient.DefaultInterval);
    }

    [Fact]
    public void 通信の設定は保存され_壊れていれば通信しない()
    {
        var path = Path.Combine(Root, "booth.json");
        Assert.True(BoothSettings.Load(path).Enabled);
        new BoothSettings { Enabled = false }.Save(path);
        Assert.False(BoothSettings.Load(path).Enabled);
        File.WriteAllText(path, "{");
        Assert.False(BoothSettings.Load(path).Enabled);
    }

    private static HttpResponseMessage Json(string text) => new() { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<Uri, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        public List<Uri> Requests { get; } = [];
        public List<DateTime> Times { get; } = [];
        public string UserAgent { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            Times.Add(DateTime.UtcNow);
            UserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(Respond(request.RequestUri!));
        }
    }
}
