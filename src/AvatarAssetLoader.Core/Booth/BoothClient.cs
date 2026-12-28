using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core.Booth;

/// <summary>登録に使う商品情報。商品説明は保存しない。</summary>
/// <param name="Variations">商品の種類の名前。対応アバターごとに分かれていることが多い。</param>
public sealed record BoothItem(int Id, string Name, string Shop, string Category, IReadOnlyList<string> Tags, string? ImageUrl, IReadOnlyList<string>? Variations = null)
{
    /// <summary>対応アバターを探すための商品説明。取得した直後だけ持ち、保存しない。</summary>
    [JsonIgnore] public string Description { get; init; } = "";

    private static readonly HashSet<string> Ambiguous = new(StringComparer.OrdinalIgnoreCase)
        { "Lime", "Plum", "Platinum", "Chocolat", "此方", "彼方" };

    /// <summary>商品ページに名前があるアバター。どこかに非対応と書かれているものは除く。</summary>
    /// <param name="aliases">日本語名と英語名の対応。どちらかがあればよい。</param>
    public IReadOnlyList<string> FindAvatars(IEnumerable<string> names, AvatarNames aliases)
    {
        string[] texts = [Name, .. Tags, .. Variations ?? []];
        return names.Where(n => aliases.Aliases(n).Any(a => texts.Any(t => BoothLink.ContainsName(t, a))
            || (!Ambiguous.Contains(a) && BoothLink.ContainsName(Description, a, isSentence: true)))
            && !texts.Append(Description).Any(t => aliases.IsUnsupported(t, n))).ToList();
    }
}

/// <summary>検索で見つかった商品。</summary>
public sealed record BoothCandidate(int Id, string Name, string Shop, string Category, string? ImageUrl);

/// <summary>商品情報を取得できない場合の例外。メッセージはそのまま画面に出す。</summary>
public sealed class BoothException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 商品の検索と、商品情報・代表画像1枚の取得を行う。
/// サーバーに負担をかけないよう、通信の間隔を空け、取得済みのものは保存した内容を返す。
/// </summary>
public sealed partial class BoothClient : IDisposable
{
    /// <summary>検索と商品情報の取得の前に空ける間隔。</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(3);

    /// <summary>画像の取得の前に空ける間隔。</summary>
    public static readonly TimeSpan DefaultImageInterval = TimeSpan.FromSeconds(1);

    /// <summary>対応状況を確認するときの商品情報の取得間隔。</summary>
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromSeconds(1);

    public const int MaxCandidates = 5;
    private const int MaxJsonBytes = 2 * 1024 * 1024;
    private const int MaxImageBytes = 10 * 1024 * 1024;

    private readonly string _folder;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _imageInterval;
    private readonly TimeSpan _checkInterval;
    private readonly Func<byte[], byte[]> _shrink;
    private readonly HttpClient _json;
    private readonly HttpClient _image;
    private readonly Dictionary<int, BoothItem> _recent = []; // 保存しない商品説明を、使っている間だけ持つ
    private readonly Dictionary<int, BoothItem> _fetched = []; // 保存していないものも含め、BOOTHから取得した内容
    private readonly Dictionary<string, string> _rejected = []; // 受け付けなかった画像と、その理由。何度も取り直さないため
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Diagnostics.Stopwatch _sinceRequest = new();
    private readonly HttpMessageHandler _handler;

    /// <param name="folder">取得した情報と画像の保存先。</param>
    /// <param name="handler">テストで通信を置き換えるときに指定する。</param>
    /// <param name="shrink">画像を保存する前に小さくする処理。小さくしない場合は、受け取ったものをそのまま返す。</param>
    public BoothClient(string folder, HttpMessageHandler? handler = null, TimeSpan? interval = null, Func<byte[], byte[]>? shrink = null, TimeSpan? imageInterval = null, TimeSpan? checkInterval = null)
    {
        _folder = folder;
        _shrink = shrink ?? (image => image);
        _interval = interval ?? DefaultInterval;
        _imageInterval = imageInterval ?? interval ?? DefaultImageInterval;
        _checkInterval = checkInterval ?? interval ?? DefaultCheckInterval;
        _handler = handler ??= new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false };
        _json = Create(handler, MaxJsonBytes);
        _image = Create(handler, MaxImageBytes);
    }

    private static HttpClient Create(HttpMessageHandler handler, int maxBytes)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = maxBytes };
        client.DefaultRequestHeaders.Add("User-Agent", "AvatarAssetLoader");
        return client;
    }

    /// <summary>保存済みの代表画像。なければnull。</summary>
    public string? FindImage(int id) => File.Exists(ImagePath(id)) ? ImagePath(id) : null;

    /// <summary>
    /// 名前で検索し、上位の商品を返す。読むのは1ページだけ。
    /// 見つからず、英語の語がつながっている場合に限り、語を分けてもう一度だけ検索する。
    /// </summary>
    public async Task<IReadOnlyList<BoothCandidate>> SearchAsync(string words, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(words)) return [];
        await _gate.WaitAsync(ct);
        try
        {
            var found = await SearchPageAsync(words, ct);
            var split = BoothLink.SplitWords(words);
            return found.Count > 0 || split == words ? found : await SearchPageAsync(split, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>画像を取得する。保存はしない。</summary>
    /// <returns>BOOTHの画像でなければnull。</returns>
    public async Task<byte[]?> DownloadImageAsync(string? url, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return ImageUri(url) is { } uri ? await DownloadAsync(_image, uri, ct, _imageInterval) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>取得した画像を、その商品の代表画像として保存する。</summary>
    public async Task SaveImageAsync(int id, byte[] image, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await WriteAsync(ImagePath(id), await Task.Run(() => _shrink(image), ct), ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>保存済みの画像を小さくする。通信はしない。</summary>
    /// <param name="isShrunk">もう小さくしてあるか。起動のたびに、すべての画像を開き直さないために使う。</param>
    /// <returns>小さくした数。使用中などで変えられないものは、元のまま残す。</returns>
    public async Task<int> ShrinkSavedImagesAsync(Func<byte[], bool>? isShrunk = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(_folder)) return 0;
        var count = 0;
        foreach (var path in Directory.GetFiles(_folder, "*.image"))
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (new FileInfo(path).Length > MaxImageBytes) continue;
                var image = await File.ReadAllBytesAsync(path, ct);
                if (isShrunk?.Invoke(image) == true) continue;
                var small = await Task.Run(() => _shrink(image), ct);
                if (small.Length >= image.Length) continue;
                await WriteAsync(path, small, ct);
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BoothException or ArgumentException or InvalidOperationException or OverflowException)
            {
                // 次に起動したときに、もう一度試す
            }
            finally
            {
                _gate.Release();
            }
        }
        return count;
    }

    /// <summary>保存済みの商品情報。なければnull。</summary>
    public BoothItem? FindItem(int id) => ReadSaved(id);

    /// <summary>アプリの起動後にBOOTHから取得した商品情報。商品説明を含む。未取得の場合はnull。</summary>
    public BoothItem? FindFetched(int id) => _fetched.GetValueOrDefault(id);

    /// <summary>保存済みでも、BOOTHの今の内容を取得する。保存はしない。</summary>
    /// <param name="isCheck">対応状況の確認時はtrueを指定し、通常より短い間隔で商品情報を取得する。</param>
    public async Task<BoothItem> FetchItemAsync(int id, CancellationToken ct = default, bool isCheck = false)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await DownloadItemAsync(id, ct, isCheck ? _checkInterval : _interval);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>取得した商品情報を保存する。</summary>
    public async Task SaveItemAsync(BoothItem item, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await WriteItemAsync(item, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BoothItem> GetItemAsync(int id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_recent.TryGetValue(id, out var recent)) return recent;
            if (ReadSaved(id) is { } saved) return saved;

            var item = await DownloadItemAsync(id, ct, _interval);
            await WriteItemAsync(item, ct);
            return item;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <returns>保存した画像の場所。画像のない商品ではnull。</returns>
    public async Task<string?> GetImageAsync(BoothItem item, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (FindImage(item.Id) is { } saved) return saved;
            if (ImageUri(item.ImageUrl) is not { } url) return null;

            if (_rejected.TryGetValue(url.AbsoluteUri, out var reason)) throw new BoothException(reason);
            var bytes = await DownloadAsync(_image, url, ct, _imageInterval);
            byte[] image;
            try { image = await Task.Run(() => _shrink(bytes), ct); }
            catch (BoothException ex)
            {
                _rejected[url.AbsoluteUri] = ex.Message;
                throw;
            }
            await WriteAsync(ImagePath(item.Id), image, ct);
            return ImagePath(item.Id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _json.Dispose();
        _image.Dispose();
        _handler.Dispose();
    }

    private async Task<BoothItem> DownloadItemAsync(int id, CancellationToken ct, TimeSpan interval) =>
        _fetched[id] = Parse(id, await DownloadAsync(_json, new Uri(BoothLink.ItemPage(id) + ".json"), ct, interval));

    private async Task WriteItemAsync(BoothItem item, CancellationToken ct)
    {
        await WriteAsync(ItemPath(item.Id), JsonSerializer.SerializeToUtf8Bytes(item), ct);
        _recent[item.Id] = item;
    }

    private static Uri? ImageUri(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme == "https" && url.Host == "booth.pximg.net" ? url : null;

    private async Task<IReadOnlyList<BoothCandidate>> SearchPageAsync(string words, CancellationToken ct)
    {
        var html = Encoding.UTF8.GetString(await DownloadAsync(_json, BoothLink.SearchPage(words), ct, _interval));
        // 商品がないページと、形式が変わって読めないページを区別する
        var cards = html.Split("<li class=\"item-card", MaxCandidates + 2).Skip(1).Take(MaxCandidates).ToList();
        if (cards.Count == 0) return html.Contains("商品は見つかりませんでした", StringComparison.Ordinal) ? [] : throw new BoothException(SearchChanged);

        var found = cards.Select(ParseCard).OfType<BoothCandidate>().ToList();
        return found.Count > 0 ? found : throw new BoothException(SearchChanged);
    }

    private static BoothCandidate? ParseCard(string card)
    {
        if (card.Length > 65536) card = card[..65536];
        if (!int.TryParse(CardIdRegex().Match(card).Groups[1].Value, out var id)) return null;
        var name = Read(CardNameRegex());
        return name.Length is 0 or > 512 ? null : new BoothCandidate(id, name, Read(CardShopRegex()), Read(CardCategoryRegex()), Read(CardImageRegex()) is { Length: > 0 } image ? image : null);

        string Read(Regex regex)
        {
            var value = WebUtility.HtmlDecode(regex.Match(card).Groups[1].Value).Trim();
            return value.Length <= 2048 ? value : "";
        }
    }

    private const string SearchChanged = "BOOTHの検索結果を読み取れませんでした。BOOTHのページの形式が変わった可能性があります。";

    [GeneratedRegex("data-product-id=\"([0-9]{1,8})\"", RegexOptions.NonBacktracking)]
    private static partial Regex CardIdRegex();

    [GeneratedRegex("item-card__title-anchor[^>]*>([^<]*)<", RegexOptions.NonBacktracking)]
    private static partial Regex CardNameRegex();

    [GeneratedRegex("class=\"item-card__shop-name\"[^>]*>([^<]*)<", RegexOptions.NonBacktracking)]
    private static partial Regex CardShopRegex();

    [GeneratedRegex("item-card__category-anchor[^>]*>([^<]*)<", RegexOptions.NonBacktracking)]
    private static partial Regex CardCategoryRegex();

    [GeneratedRegex("data-original=\"([^\"]+)\"", RegexOptions.NonBacktracking)]
    private static partial Regex CardImageRegex();

    private async Task<byte[]> DownloadAsync(HttpClient client, Uri url, CancellationToken ct, TimeSpan interval)
    {
        var wait = _sinceRequest.IsRunning ? interval - _sinceRequest.Elapsed : TimeSpan.Zero;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        try
        {
            using var response = await client.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                var message = client == _image ? "商品画像が見つかりませんでした。"
                    : url.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) ? "指定したIDの商品が見つかりませんでした。非公開または販売終了の可能性があります。"
                    : "BOOTHの検索ページが見つかりませんでした。";
                throw new BoothException(message, Status(response));
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new BoothException("BOOTHへのアクセスが一時的に制限されています。少し時間をおいてお試しください。", Status(response));
            if (!response.IsSuccessStatusCode) throw new BoothException($"BOOTHからデータを取得できませんでした（HTTP {(int)response.StatusCode}）。", Status(response));
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new BoothException(client == _image ? "画像が10MBを超えています。" : "BOOTHの応答が2MBを超えています。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new BoothException("BOOTHに接続できませんでした。インターネット接続を確認してください。", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new BoothException("BOOTHから応答がありませんでした。少し時間をおいてお試しください。", ex);
        }
        finally
        {
            _sinceRequest.Restart();
        }
    }

    // ログで原因を見分けられるようにする
    private static HttpRequestException Status(HttpResponseMessage response) => new($"HTTP {(int)response.StatusCode}", null, response.StatusCode);

    // 公開仕様ではないため、名前以外の項目は欠けていても読めるようにする
    private static BoothItem Parse(int id, byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (Text(root, "name") is not { Length: > 0 } name) throw new BoothException(FormatChanged);

            var tags = Items(root, "tags").Select(t => Text(t, "name")).OfType<string>().ToList();
            var variations = Items(root, "variations").Select(v => Text(v, "name")).OfType<string>().Where(v => v.Length > 0).ToList();
            var image = Items(root, "images").Select(i => Text(i, "original")).FirstOrDefault(i => i is not null);
            return new BoothItem(id, name, Text(Child(root, "shop"), "name") ?? "", Text(Child(root, "category"), "name") ?? "", tags, image, variations) { Description = Text(root, "description") ?? "" };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new BoothException(FormatChanged, ex);
        }
    }

    private const string FormatChanged = "BOOTHの商品情報を読み取れませんでした。BOOTHのページの形式が変わった可能性があります。";

    private static JsonElement Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement parent, string name) =>
        Child(parent, name) is { ValueKind: JsonValueKind.String } value
            ? Limit(value, name) : null;

    // 1つの項目がおかしいだけで、商品全体を読めなくしない。長い文字は切り詰め、読めない文字やURLは、ないものとして扱う
    private static string? Limit(JsonElement element, string name)
    {
        string value;
        try { value = element.GetString()!; }
        catch (InvalidOperationException) { return null; }

        if (name == "original") return value.Length > 2048 ? null : value;
        var max = name == "description" ? 65536 : 512;
        if (value.Length <= max) return value;
        return value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
    }

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        Child(parent, name) is { ValueKind: JsonValueKind.Array } value
            ? value.EnumerateArray().Take(512)
            : [];

    // ---- 保存

    private string ItemPath(int id) => Path.Combine(_folder, $"{id}.json");
    private string ImagePath(int id) => Path.Combine(_folder, $"{id}.image");

    private BoothItem? ReadSaved(int id)
    {
        try
        {
            return File.Exists(ItemPath(id)) ? JsonSerializer.Deserialize<BoothItem>(File.ReadAllBytes(ItemPath(id))) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // 壊れていたら取得し直す
        }
    }

    private async Task WriteAsync(string path, byte[] content, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        await File.WriteAllBytesAsync(path + ".tmp", content, ct);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
