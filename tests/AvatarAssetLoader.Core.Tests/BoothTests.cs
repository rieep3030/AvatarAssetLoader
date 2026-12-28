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

    [Theory]
    [InlineData("{\"name\":\"\\uD800\"}")]
    [InlineData("{\"name\":\"\\uDC00\"}")]
    public async Task 不正な文字列は商品情報のエラーになる(string json)
    {
        using var client = Client();
        _handler.Respond = _ => Json(json);
        await Assert.ThrowsAsync<BoothException>(() => client.GetItemAsync(1));
    }

    [Fact]
    public async Task 長すぎる項目は切り詰め応答サイズには上限がある()
    {
        using var client = Client();
        _handler.Respond = _ => Json("{\"name\":\"" + new string('a', 511) + "\\uD83D\\uDE00\",\"description\":\"\\uD83D\",\"tags\":["
            + string.Join(",", Enumerable.Repeat("{\"name\":\"t\"}", 600)) + "],\"images\":[{\"original\":\"https://booth.pximg.net/" + new string('a', 2048) + "\"}]}");
        var item = await client.GetItemAsync(1);
        Assert.Equal((new string('a', 511), "", 512, null), (item.Name, item.Description, item.Tags.Count, item.ImageUrl)); // 文字の途中では切らない
        _handler.Respond = _ => Json(new string('x', 2 * 1024 * 1024 + 1));
        Assert.Contains("2MB", (await Assert.ThrowsAsync<BoothException>(() => client.SearchAsync("abc"))).Message);
    }

    [Fact]
    public async Task 空の検索は送信せず画像と検索のエラーを区別する()
    {
        using var client = Client();
        _handler.Respond = _ => throw new InvalidOperationException();
        Assert.Empty(await client.SearchAsync("  "));
        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Contains("検索", (await Assert.ThrowsAsync<BoothException>(() => client.SearchAsync("abc"))).Message);
        Assert.Contains("画像", (await Assert.ThrowsAsync<BoothException>(() => client.DownloadImageAsync("https://booth.pximg.net/a.jpg"))).Message);
    }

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

    [Fact]
    public async Task 受け付けない画像は何度も取り直さない()
    {
        _handler.Respond = r => r.Host == "booth.pm" ? Json(ItemJson) : new HttpResponseMessage { Content = new ByteArrayContent([1]) };
        using var client = new BoothClient(Path.Combine(Root, "booth"), _handler, TimeSpan.Zero, _ => throw new BoothException("対応していません。"));
        var item = await client.GetItemAsync(1234567);
        for (var i = 0; i < 3; i++) Assert.Equal("対応していません。", (await Assert.ThrowsAsync<BoothException>(() => client.GetImageAsync(item))).Message);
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
    public async Task 画像の前だけ短い間隔にする()
    {
        _handler.Respond = _ => Json(ItemJson);
        using var client = new BoothClient(Path.Combine(Root, "booth"), _handler, TimeSpan.FromMilliseconds(900), imageInterval: TimeSpan.FromMilliseconds(300));
        await client.GetItemAsync(1);
        await client.DownloadImageAsync("https://booth.pximg.net/a.jpg");
        await client.DownloadImageAsync("https://booth.pximg.net/b.jpg");
        await client.GetItemAsync(2);
        var waits = _handler.Times.Zip(_handler.Times.Skip(1), (a, b) => (b - a).TotalMilliseconds).ToList();
        Assert.All(waits.Take(2), w => Assert.InRange(w, 290, 890));
        Assert.True(waits[2] >= 890); // 画像の後でも、商品情報は長いほうの間隔を空ける
        Assert.Equal(TimeSpan.FromSeconds(1), BoothClient.DefaultImageInterval);
    }

    [Fact]
    public async Task 対応アセットの確認だけ短い間隔で商品情報を取得する()
    {
        _handler.Respond = _ => Json(ItemJson);
        using var client = new BoothClient(Path.Combine(Root, "booth"), _handler, TimeSpan.FromMilliseconds(900), checkInterval: TimeSpan.FromMilliseconds(300));
        await client.FetchItemAsync(1, isCheck: true);
        await client.FetchItemAsync(2, isCheck: true);
        await client.FetchItemAsync(3);
        var waits = _handler.Times.Zip(_handler.Times.Skip(1), (a, b) => (b - a).TotalMilliseconds).ToList();
        Assert.InRange(waits[0], 290, 890);
        Assert.True(waits[1] >= 890);
        Assert.Equal((TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)), (BoothClient.DefaultCheckInterval, BoothClient.DefaultInterval));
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

    [Fact]
    public async Task 検索結果の上位5件を読む()
    {
        _handler.Respond = _ => Json(string.Concat(Enumerable.Range(1, 7).Select(i => Card(i, $"見本 &amp; 衣装{i}"))));
        using var client = Client();
        var found = await client.SearchAsync("見本 衣装");

        Assert.Equal([1, 2, 3, 4, 5], found.Select(c => c.Id));
        Assert.Equal(new BoothCandidate(1, "見本 & 衣装1", "見本工房", "3D衣装", "https://booth.pximg.net/1.jpg"), found[0]);
        Assert.Equal("https://booth.pm/ja/search/%E8%A6%8B%E6%9C%AC%20%E8%A1%A3%E8%A3%85", _handler.Requests.Single().AbsoluteUri);
        Assert.False(Directory.Exists(Path.Combine(Root, "booth"))); // 保存しない
    }

    [Fact]
    public async Task 見つからなければ_つながった英語を分けて1回だけ検索し直す()
    {
        _handler.Respond = r => Json(r.AbsoluteUri.Contains("%20") ? Card(1, "Sample Dress") : NoResult);
        using var client = Client();
        Assert.Equal(1, (await client.SearchAsync("SampleDress")).Single().Id);
        Assert.Equal(2, _handler.Requests.Count);

        _handler.Respond = _ => Json(NoResult);
        Assert.Empty(await client.SearchAsync("見本"));
        Assert.Equal(3, _handler.Requests.Count);
    }

    [Theory]
    [InlineData("<html>booth.pm</html>")]
    [InlineData("<li class=\"item-card \"></li>")]
    public async Task 検索結果の形式が変わった場合は_見つからない場合と区別する(string body)
    {
        _handler.Respond = _ => Json(body);
        using var client = Client();
        Assert.Contains("形式が変わった", (await Assert.ThrowsAsync<BoothException>(() => client.SearchAsync("a"))).Message);
    }

    [Theory]
    [InlineData("SampleDress Manuka", "SampleDress", "マヌカ")]
    [InlineData("Manuka SampleDress", "SampleDress", "マヌカ")]
    [InlineData("SampleDressManuka", "SampleDress", "マヌカ")]
    [InlineData("見本ドレス マヌカ用", "見本ドレス", "マヌカ")]
    [InlineData("Sample Dress for MANUKA", "Sample Dress", "マヌカ")]
    [InlineData("SampleDressFullPack", "SampleDress", "")]
    [InlineData("Sample Dress Full Pack", "Sample Dress", "")]
    [InlineData("見本ドレス フルパック", "見本ドレス", "")]
    [InlineData("SampleDress Fullpack Shinano", "SampleDress", "")] // 登録していないアバターも除く
    [InlineData("Manuka", "Manuka", "マヌカ")] // 除くと何も残らない
    [InlineData("Manuka Fullpack", "Manuka", "マヌカ")]
    [InlineData("Fullpack", "Fullpack", "")]
    [InlineData("SampleDress TestNeko", "SampleDress", "見本ネコ")] // 商品名の表記
    [InlineData("SampleDress 自作", "SampleDress", "自作")]
    [InlineData("Manukans Dress", "Manukans Dress", "")]
    [InlineData("", "", "")]
    public void 検索語とアバター名を分ける(string text, string words, string avatars)
    {
        var names = new AvatarNames([("マヌカ", "オリジナル3Dモデル「マヌカ」"), ("見本ネコ", "【セール】見本ネコ -TestNeko- / オリジナル3Dモデル"), ("自作", null)]);
        var hint = names.Split(text);
        Assert.Equal((words, avatars), (hint.Words, string.Join(",", hint.Avatars)));
    }

    [Theory]
    [InlineData("ミナト", "ミナト Minato / オリジナル3Dモデル", "Minato")]
    [InlineData("ミナト", "Minato〈ミナト〉", "Minato")]
    [InlineData("Minato", "ミナト Minato", "ミナト")]
    [InlineData("Minato", "オリジナル3Dモデル「minato」-ミナト-", "ミナト")]
    [InlineData("ミナト", "ミナト / ver.2.5", null)]
    [InlineData("Minato", "オリジナル3Dモデル Minato", null)]
    [InlineData("ミナト", "ミナト - PhysBone", null)]
    [InlineData("Minato", "Minato - キャラクター", null)]
    [InlineData("ミナト", "別の名前", null)]
    [InlineData("ミナト", "ミナト Minato オリジナル3Dモデル", "Minato")]
    [InlineData("ミナト", "ミナト Minato ver1.0", "Minato")]
    [InlineData("Minato", "ケモノ「Minato」", null)]
    [InlineData("ミナト", "VRoid「ミナト」", null)]
    [InlineData("ミナト", "Blender ミナト", null)]
    public void 商品名から別の表記を読む(string name, string title, string? expected) =>
        Assert.Equal(expected is null ? [name] : [name, expected], new AvatarNames([(name, title)]).Aliases(name));

    [Theory]
    [InlineData("萌え", "萌", false)]
    [InlineData("萌専用", "萌", true)]
    [InlineData("しおり", "しお", false)]
    [InlineData("しおちゃん用", "しお", true)]
    [InlineData("しお対応", "しお", true)]
    [InlineData("アリス対応", "アリス", true)]
    [InlineData("アリスト", "アリス", false)]
    [InlineData("for alice.", "Alice", true)]
    [InlineData("Malice / Alice", "Alice", true)]
    [InlineData("Malice", "Alice", false)]
    [InlineData("【雪】対応", "雪", true)]
    [InlineData("Alice対応", "Alice", true)]
    [InlineData("a", "", false)]
    public void アバター名が単語として含まれるか(string text, string name, bool expected) => Assert.Equal(expected, BoothLink.ContainsName(text, name, isSentence: true));

    [Theory]
    [InlineData("しなのちゃん用ドレス", "しなの")]
    [InlineData("しなのver", "しなの")]
    [InlineData("衣装しなの対応", "しなの")]
    [InlineData("桔梗セット", "桔梗")]
    [InlineData("愛莉と桔梗に対応", "愛莉")]
    public void 商品名とタグでは短い名前も続けて書いたまま探す(string text, string name)
    {
        var aliases = new AvatarNames([(name, null)]);
        Assert.Equal([name], new BoothItem(1, text, "", "", [], null).FindAvatars([name], aliases));
        Assert.Equal([name], new BoothItem(1, "a", "", "", [text], null).FindAvatars([name], aliases));
        Assert.Empty(new BoothItem(1, "a", "", "", [], null) { Description = name + "えの服" }.FindAvatars([name], aliases));
    }

    [Theory]
    [InlineData("マヌカ非対応", false)]
    [InlineData("マヌカは未対応です", false)]
    [InlineData("マヌカ（非対応）", false)]
    [InlineData("【マヌカ非対応】ドレス", false)]
    [InlineData("マヌカ：非対応", false)]
    [InlineData("【マヌカ】には対応していません", false)]
    [InlineData("マヌカちゃんには対応しておりません", false)]
    [InlineData("Manuka 非対応", false)]
    [InlineData("マヌカ（Manuka）は非対応", false)]
    [InlineData("マヌカ、しなのは非対応", false)]
    [InlineData("しなの・マヌカは非対応", false)]
    [InlineData("「マヌカ」と「独自」は非対応", false)] // 登録済みの名前も読み飛ばす
    [InlineData("マヌカ（Manuka）、しなの（Shinano）、桔梗には対応していません", false)]
    [InlineData("非対応：マヌカ", false)]
    [InlineData("対応：しなの 非対応アバター：桔梗、マヌカ", false)]
    [InlineData("【非対応】Quest、マヌカ", false)]
    [InlineData("対応：しなの 非対応：マヌカ", false)]
    [InlineData("しなの対応。非対応：マヌカ", false)]
    [InlineData("しなのやマヌカには対応できません", false)]
    [InlineData("対応：マヌカ\n旧版マヌカは非対応", false)] // 両方あるときは付けない
    [InlineData("マヌカ対応", true)]
    [InlineData("マヌカ以外は非対応", true)]
    [InlineData("マヌカ、しなの以外は非対応", true)]
    [InlineData("非対応：マヌカ以外", true)]
    [InlineData("マヌカ対応、しなのは非対応", true)]
    [InlineData("マヌカ、しなの対応、桔梗は非対応", true)]
    [InlineData("マヌカ（しなのは非対応）", true)]
    [InlineData("対応：マヌカ 非対応：しなの", true)]
    [InlineData("対応：マヌカ、非対応アバター：しなの", true)]
    [InlineData("対応：マヌカ【非対応】しなの", true)]
    [InlineData("対応：マヌカ\n非対応：しなの", true)]
    [InlineData("非対応：しなの 対応：マヌカ", true)]
    [InlineData("非対応：しなの\nマヌカ", true)]
    [InlineData("非対応：Quest マヌカ専用", true)]
    [InlineData("マヌカ Quest非対応", true)]
    [InlineData("マヌカ、Quest非対応", true)]
    [InlineData("【Quest非対応】マヌカ用ドレス", true)]
    [InlineData("【Quest 非対応】マヌカ ドレス", true)]
    [InlineData("【VRM / Quest 非対応】マヌカ・しなの ドレス", true)]
    [InlineData("【Quest：非対応】マヌカ ドレス", true)]
    [InlineData("Quest 非対応：マヌカ", true)]
    [InlineData("非対応：マヌカ、しなの以外", true)]
    [InlineData("非対応：マヌカを除くすべて", true)]
    [InlineData("マヌカ非対応の帽子", false)]
    [InlineData("マヌカ対応 / PhysBone未対応", true)]
    public void 非対応と書かれたアバターは除く(string text, bool expected)
    {
        var aliases = new AvatarNames([("マヌカ", null), ("独自", null)]);
        string[] names = expected ? ["マヌカ"] : [];
        Assert.Equal(names, new BoothItem(1, text, "", "", [], null).FindAvatars(["マヌカ"], aliases));
        Assert.Equal(names, new BoothItem(1, "a", "", "", [text], null).FindAvatars(["マヌカ"], aliases));
        Assert.Equal(names, new BoothItem(1, "a", "", "", [], null, [text]).FindAvatars(["マヌカ"], aliases));
        Assert.Equal(names, new BoothItem(1, "a", "", "", [], null) { Description = text }.FindAvatars(["マヌカ"], aliases));
        Assert.Equal(names, new BoothItem(1, "マヌカ用ドレス", "", "", [], null) { Description = text }.FindAvatars(["マヌカ"], aliases)); // 別の欄に名前があっても同じ
    }

    [Fact]
    public void 非対応かを調べきれない長い文章では_止まらずに非対応ではないとみなす()
    {
        var aliases = new AvatarNames([("ナナセ", null), ("ノワール", null)]);
        var time = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(aliases.IsUnsupported(string.Concat(Enumerable.Repeat("・ナナセ・ノワール", 7000)) + " Quest非対応", "ナナセ"));
        Assert.InRange(time.ElapsedMilliseconds, 0, 5000);
    }

    [Theory]
    [InlineData("萌", "萌には非対応")]
    [InlineData("しお", "マヌカとしおは非対応")]
    [InlineData("Lime", "Lime非対応")]
    public void 商品説明で探さない名前でも_非対応なら除く(string name, string description) =>
        Assert.Empty(new BoothItem(1, name + "用ドレス", "", "", [], null) { Description = description }.FindAvatars([name], new AvatarNames([(name, null)])));

    [Fact]
    public async Task 商品ページからアバターを探す()
    {
        _handler.Respond = _ => Json(ItemJson.Replace("保存しない説明", "アリス対応 / Manuka").Replace("\"tags\"", "\"variations\":[{\"name\":\"Belle用\"},{\"name\":null}],\"tags\""));
        using var client = Client();
        string[] names = ["アリス", "ベル", "カノン", "マヌカ"];
        var aliases = new AvatarNames([("アリス", null), ("ベル", "ベル -Belle-")]);
        Assert.Equal(["アリス", "ベル", "マヌカ"], (await client.GetItemAsync(1234567)).FindAvatars(names, aliases));
        Assert.Equal(["アリス", "ベル", "マヌカ"], (await client.GetItemAsync(1234567)).FindAvatars(names, aliases)); // 選び直したとき

        using var next = Client();
        Assert.Equal(["ベル"], (await next.GetItemAsync(1234567)).FindAvatars(names, aliases)); // 説明は保存しないため、種類の名前だけで探す
    }

    [Fact]
    public async Task 前の版で保存した商品情報も読める()
    {
        Directory.CreateDirectory(Path.Combine(Root, "booth"));
        File.WriteAllText(Path.Combine(Root, "booth", "5.json"), """{"Id":5,"Name":"前の版","Shop":"","Category":"","Tags":["a"],"ImageUrl":null}""");
        using var client = Client();
        Assert.Empty((await client.GetItemAsync(5)).FindAvatars(["ベル"], new AvatarNames([])));
        Assert.Equal("前の版", client.FindItem(5)?.Name);
        Assert.Null(client.FindItem(6));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task 取り直した内容は_保存するまで前の内容を変えない()
    {
        _handler.Respond = _ => Json(ItemJson);
        using var client = Client();
        await client.GetItemAsync(1234567);

        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<BoothException>(() => client.FetchItemAsync(1234567));

        _handler.Respond = _ => Json(ItemJson.Replace("テスト衣装", "新しい名前"));
        var item = await client.FetchItemAsync(1234567);
        Assert.Equal("新しい名前", item.Name);
        Assert.Equal("テスト衣装", client.FindItem(1234567)?.Name);
        await client.SaveItemAsync(item);
        Assert.Equal("新しい名前", client.FindItem(1234567)?.Name);
    }

    [Fact]
    public async Task 画像は小さくして保存し_保存済みのものも小さくする()
    {
        var folder = Path.Combine(Root, "booth");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "7.image"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(folder, "8.image"), [1]);
        _handler.Respond = _ => new HttpResponseMessage { Content = new ByteArrayContent([1, 2, 3, 4]) };
        using var client = new BoothClient(folder, _handler, TimeSpan.Zero, image => image.Length > 2 ? image[..2] : image);

        Assert.Equal(0, await client.ShrinkSavedImagesAsync(_ => true));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(client.FindImage(7)!));
        Assert.Equal(1, await client.ShrinkSavedImagesAsync(_ => false));
        Assert.Equal([1, 2], File.ReadAllBytes(client.FindImage(7)!));
        Assert.Equal(0, await client.ShrinkSavedImagesAsync());
        Assert.Empty(_handler.Requests);

        await client.GetImageAsync(new BoothItem(9, "a", "", "", [], "https://booth.pximg.net/a.jpg"));
        Assert.Equal([1, 2], File.ReadAllBytes(client.FindImage(9)!));

        Assert.Equal([1, 2, 3, 4], await client.DownloadImageAsync("https://booth.pximg.net/a.jpg"));
        Assert.Null(await client.DownloadImageAsync("https://example.com/a.jpg"));
        await client.SaveImageAsync(7, [5, 6, 7]);
        Assert.Equal([5, 6], File.ReadAllBytes(client.FindImage(7)!));
    }

    [Fact]
    public void 圧縮の設定は最初からオンで_通信の設定と別に保存される()
    {
        var path = Path.Combine(Root, "booth.json");
        File.WriteAllText(path, """{"Enabled":false}"""); // 前の版で保存したもの
        Assert.True(BoothSettings.Load(path).CompressImages);
        new BoothSettings { CompressImages = false }.Save(path);
        Assert.Equal((true, false), (BoothSettings.Load(path).Enabled, BoothSettings.Load(path).CompressImages));
    }

    private const string NoResult = "<h2>条件に一致する商品は見つかりませんでした。</h2>";

    private static string Card(int id, string name) => $"""
        <li class="item-card l-card " data-product-id="{id}"><a class="js-thumbnail-image" data-original="https://booth.pximg.net/{id}.jpg"></a>
        <a class="item-card__category-anchor nav-reverse" href="x">3D衣装</a><a class="item-card__title-anchor--multiline nav" href="x">{name}</a>
        <div class="item-card__shop-name">見本工房</div></li>
        """;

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
