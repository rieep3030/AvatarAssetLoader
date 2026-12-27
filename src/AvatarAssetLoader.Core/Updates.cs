using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core;

/// <summary>アップデートの確認やダウンロードができなかった。メッセージはそのまま画面に出せる。</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>アプリの番号。0.7.0か0.7.0-pre.1の形だけを扱う。</summary>
public sealed partial record AppVersion(int Major, int Minor, int Patch, string Label, int Number) : IComparable<AppVersion>
{
    public bool IsPrerelease => Label.Length > 0;

    /// <summary>「-pre.1」などを除いた番号。</summary>
    public AppVersion Release => this with { Label = "", Number = 0 };

    /// <summary>読めない番号ならnull。開発中に動かしたときなど。</summary>
    public static AppVersion? Parse(string? text)
    {
        var m = Pattern().Match(text ?? "");
        return m.Success ? new(Read(1), Read(2), Read(3), m.Groups[4].Value, m.Groups[5].Success ? Read(5) : 0) : null;
        int Read(int group) => int.Parse(m.Groups[group].ValueSpan);
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        var order = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (order != 0) return order;
        if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1; // 0.7.0-pre.1は0.7.0より前
        order = string.CompareOrdinal(Label, other.Label);
        return order != 0 ? order : Number.CompareTo(other.Number);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (IsPrerelease ? $"-{Label}.{Number}" : "");

    [GeneratedRegex(@"\A([0-9]{1,6})\.([0-9]{1,6})\.([0-9]{1,6})(?:-(alpha|beta|pre|rc)\.([0-9]{1,6}))?\z")]
    private static partial Regex Pattern();
}

/// <summary>配布中の版。</summary>
public sealed record UpdateInfo(AppVersion Version, string Url, string Sha256);

/// <summary>アップデートの設定と、前に開いたときの記録。</summary>
public sealed class UpdateSettings
{
    /// <summary>起動したときに確かめる。</summary>
    public bool CheckOnStartup { get; set; } = true;

    /// <summary>最後に確かめられた日時。</summary>
    public DateTimeOffset? LastChecked { get; set; }

    /// <summary>前に開いたときの番号。</summary>
    public string? LastVersion { get; set; }

    /// <summary>入れ替えようとした番号。開き直したときに、入れ替わったかを調べる。</summary>
    public string? Pending { get; set; }

    /// <summary>今日まだ確かめていなければtrue。時計を戻したときも確かめる。</summary>
    public bool IsDue(DateTimeOffset now) => CheckOnStartup && LastChecked?.ToLocalTime().Date != now.ToLocalTime().Date;

    public static UpdateSettings Load(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new() { CheckOnStartup = false }; // 止めていた可能性があるため、通信しない側に倒す
        }
    }

    public void Save(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var working = filePath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(this));
        File.Move(working, filePath, overwrite: true);
    }
}

/// <summary>アップデートの確認、ダウンロード、入れ替えの開始。</summary>
public sealed class Updater : IDisposable
{
    public const string InfoUrl = "https://rieep3030.github.io/AvatarAssetLoader/update.json";
    public const string ReleasesUrl = "https://github.com/rieep3030/AvatarAssetLoader/releases";

    private readonly HttpClient _http;
    private readonly string _folder;

    private readonly string? _baseId;

    /// <param name="folder">インストーラーを一時的に置く場所。</param>
    /// <param name="baseId">今入っている土台の番号。<see cref="ReadBaseId"/>で読む。</param>
    public Updater(string folder, string? baseId = null, HttpMessageHandler? handler = null)
    {
        (_folder, _baseId) = (folder, baseId);
        _http = new HttpClient(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AvatarAssetLoader");
    }

    /// <summary>土台が同じでも、全部入りを使う。軽い更新で入れ替わらなかったときのため。</summary>
    public bool UseFull { get; set; }

    /// <summary>途中で止まったとみなすまでの時間。</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>今の版より新しければ返す。pre版を使っているときだけ、pre版も対象にする。</summary>
    public async Task<UpdateInfo?> CheckAsync(AppVersion current, CancellationToken ct = default)
    {
        try
        {
            using var json = JsonDocument.Parse(await _http.GetStringAsync(InfoUrl, ct));
            var found = new List<UpdateInfo>();
            foreach (var name in current.IsPrerelease ? ["stable", "pre"] : new[] { "stable" })
                if (json.RootElement.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null) found.Add(Read(item));
            return found.Where(x => x.Version.CompareTo(current) > 0).MaxBy(x => x.Version);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new UpdateException("アップデート情報はまだ公開されていません。", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException("アップデートを確認できませんでした。インターネット接続を確認してください。", ex);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new UpdateException("アップデート情報を読み込めませんでした。", ex);
        }
    }

    /// <summary>土台（.NETなど、アプリ以外の部品）の番号。インストーラーが、ファイルの一覧と一緒に置く。</summary>
    public static string? ReadBaseId(string appFolder)
    {
        try { return File.ReadLines(Path.Combine(appFolder, "base.txt")).FirstOrDefault(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // 情報が書き換えられても、このリポジトリのリリース以外からは取得しない
    private UpdateInfo Read(JsonElement item)
    {
        var version = AppVersion.Parse(item.GetProperty("version").GetString());
        var kind = "setup-offline";
        // 土台が同じなら、アプリの部品だけの小さいものを使う
        if (!UseFull && _baseId is { Length: 16 } && item.TryGetProperty("update", out var update) && update.ValueKind != JsonValueKind.Null && update.GetProperty("base").GetString() == _baseId)
            (item, kind) = (update, $"update-{_baseId}");
        var url = item.GetProperty("url").GetString();
        var sha256 = item.GetProperty("sha256").GetString();
        if (version is null || sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit)
            || url != $"{ReleasesUrl}/download/v{version}/AvatarAssetLoader-v{version}-{kind}.exe")
            throw new JsonException("Unexpected update information.");
        return new(version, url, sha256);
    }

    /// <summary>インストーラーを取得し、SHA-256が合うことを確かめて、その場所を返す。</summary>
    /// <param name="progress">0から1まで。</param>
    public async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var path = Path.Combine(_folder, $"AvatarAssetLoader-v{update.Version}-setup.exe");
        var working = path + ".part";
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            Directory.CreateDirectory(_folder);
            stall.CancelAfter(StallTimeout);
            using var response = await _http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateException("このバージョンの配布を終了しました。時間をおいてもう一度確認してください。");
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(stall.Token))
            await using (var file = File.Create(working))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
                {
                    stall.CancelAfter(StallTimeout);
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                    done += read;
                    if (total > 0) progress?.Report((double)done / total.Value);
                }
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("ダウンロードしたファイルが配布元のファイルと一致しません。もう一度お試しください。");
            File.Move(working, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException("アップデートをダウンロードできませんでした。インターネット接続を確認してください。", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException("アップデートをダウンロードできませんでした。インターネット接続と、ドライブの空き容量を確認してください。", ex);
        }
        finally
        {
            Delete(working);
        }
    }

    /// <summary>インストーラーで入れたものか。zipのexeは、入れ替える場所が違うため更新しない。</summary>
    public static bool IsInstalled(string appFolder) => File.Exists(Path.Combine(appFolder, "unins000.exe"));

    /// <summary>入れ替えを始める。この後すぐにアプリを終了する。終わると、インストーラーがアプリを開き直す。</summary>
    public void StartInstaller(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path, Arguments(Path.Combine(_folder, "setup.log"))));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new UpdateException("インストーラーを起動できませんでした。", ex);
        }
    }

    public static IReadOnlyList<string> Arguments(string logPath) =>
        ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1", $"/LOG={logPath}"];

    /// <summary>使い終わったインストーラーを消す。まだ動いていて消せないものは、次の起動で消す。</summary>
    public void Clean()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var file in Directory.GetFiles(_folder, "AvatarAssetLoader-v*")) Delete(file);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>「開発記録.md」の版ごとの「更新内容」。exeに入れてある。</summary>
public static partial class ReleaseNotes
{
    /// <summary>前に開いた版より後で、今の版までの更新内容。前の版が分からなければ、今の版の分だけ。</summary>
    public static IReadOnlyList<string> Read(AppVersion? previous, AppVersion current)
    {
        using var reader = new StreamReader(typeof(ReleaseNotes).Assembly.GetManifestResourceStream("ReleaseNotes.md")!);
        return Read(reader.ReadToEnd(), previous, current);
    }

    public static IReadOnlyList<string> Read(string markdown, AppVersion? previous, AppVersion current)
    {
        var notes = new List<string>();
        var isTarget = false;
        var isNotes = false;
        foreach (var line in markdown.Split('\n').Select(x => x.TrimEnd()))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var version = AppVersion.Parse(Heading().Match(line).Groups[1].Value);
                isTarget = version is not null && (version == current.Release
                    || (previous is not null && version.CompareTo(previous) > 0 && version.CompareTo(current) < 0));
                isNotes = false;
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal)) isNotes = line == "### 更新内容";
            else if (isTarget && isNotes && line.StartsWith("- ", StringComparison.Ordinal)) notes.Add(line[2..]);
        }
        return notes;
    }

    [GeneratedRegex(@"\A## v([0-9]+\.[0-9]+\.[0-9]+)(?![0-9.])")]
    private static partial Regex Heading();
}
