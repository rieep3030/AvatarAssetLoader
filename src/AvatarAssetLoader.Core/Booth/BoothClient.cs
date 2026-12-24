using System.Net;
using System.Text.Json;

namespace AvatarAssetLoader.Core.Booth;

/// <summary>登録に使う商品情報。商品説明は保存しない。</summary>
public sealed record BoothItem(int Id, string Name, string Shop, string Category, IReadOnlyList<string> Tags, string? ImageUrl);

/// <summary>商品情報を取得できない場合の例外。メッセージはそのまま画面に出す。</summary>
public sealed class BoothException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 商品IDを指定して、商品情報と代表画像1枚を取得する。
/// サーバーに負担をかけないよう、通信の間隔を空け、取得済みのものは保存した内容を返す。
/// </summary>
public sealed class BoothClient : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(3);
    private const int MaxJsonBytes = 2 * 1024 * 1024;
    private const int MaxImageBytes = 10 * 1024 * 1024;

    private readonly string _folder;
    private readonly TimeSpan _interval;
    private readonly HttpClient _json;
    private readonly HttpClient _image;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _nextRequest = DateTime.MinValue;

    /// <param name="folder">取得した情報と画像の保存先。</param>
    /// <param name="handler">テストで通信を置き換えるときに指定する。</param>
    public BoothClient(string folder, HttpMessageHandler? handler = null, TimeSpan? interval = null)
    {
        _folder = folder;
        _interval = interval ?? DefaultInterval;
        handler ??= new SocketsHttpHandler { UseCookies = false };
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

    public async Task<BoothItem> GetItemAsync(int id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (ReadSaved(id) is { } saved) return saved;

            var bytes = await DownloadAsync(_json, new Uri(BoothLink.ItemPage(id) + ".json"), ct);
            var item = Parse(id, bytes);
            await WriteAsync(ItemPath(id), JsonSerializer.SerializeToUtf8Bytes(item), ct);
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
            if (!Uri.TryCreate(item.ImageUrl, UriKind.Absolute, out var url) || url.Scheme != "https" || url.Host != "booth.pximg.net") return null;

            await WriteAsync(ImagePath(item.Id), await DownloadAsync(_image, url, ct), ct);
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
    }

    private async Task<byte[]> DownloadAsync(HttpClient client, Uri url, CancellationToken ct)
    {
        var wait = _nextRequest - DateTime.UtcNow;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        try
        {
            using var response = await client.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new BoothException("この商品IDの商品は見つかりませんでした。非公開か、販売が終了した可能性があります。", Status(response));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new BoothException("BOOTHへのアクセスが制限されています。時間をおいてから試してください。", Status(response));
            if (!response.IsSuccessStatusCode) throw new BoothException($"BOOTHから取得できませんでした（HTTP {(int)response.StatusCode}）。", Status(response));
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            throw new BoothException("BOOTHに接続できませんでした。インターネット接続を確認してください。", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new BoothException("BOOTHからの応答がありませんでした。時間をおいてから試してください。", ex);
        }
        finally
        {
            _nextRequest = DateTime.UtcNow + _interval;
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
            var image = Items(root, "images").Select(i => Text(i, "original")).FirstOrDefault(i => i is not null);
            return new BoothItem(id, name, Text(Child(root, "shop"), "name") ?? "", Text(Child(root, "category"), "name") ?? "", tags, image);
        }
        catch (JsonException ex)
        {
            throw new BoothException(FormatChanged, ex);
        }
    }

    private const string FormatChanged = "BOOTHの商品情報を読み取れませんでした。BOOTH側の形式が変わった可能性があります。";

    private static JsonElement Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement parent, string name) =>
        Child(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        Child(parent, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : [];

    // ---- 保存

    private string ItemPath(int id) => Path.Combine(_folder, $"{id}.json");
    private string ImagePath(int id) => Path.Combine(_folder, $"{id}.image");

    private BoothItem? ReadSaved(int id)
    {
        try
        {
            return File.Exists(ItemPath(id)) ? JsonSerializer.Deserialize<BoothItem>(File.ReadAllBytes(ItemPath(id))) : null;
        }
        catch (JsonException)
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
