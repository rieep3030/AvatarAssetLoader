using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AvatarAssetLoader.Core;

/// <summary>Fatalは、想定していないエラーで止まったときと、起動できなかったときに使う。</summary>
public enum LogLevel { Info, Warning, Error, Fatal }

/// <param name="Zone">地域の名前（例: Asia/Tokyo）。</param>
public sealed record LogEntry(DateTimeOffset Time, string Zone, LogLevel Level, string Text)
{
    public override string ToString() =>
        $"{Time.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)} [{Zone}] {Level switch { LogLevel.Info => "INFO ", LogLevel.Warning => "WARN ", LogLevel.Error => "ERROR", _ => "FATAL" }} {Text}";
}

/// <summary>不具合を調べるための記録。画面用に新しいものを覚え、日ごとのファイルにも残す。</summary>
/// <remarks>文は英語で書く。認証情報とUnityの起動引数は渡さないこと。記録できないことを理由に、元の処理を止めない。</remarks>
public sealed partial class AppLog
{
    public const int MaxEntries = 1000;
    private const int DaysToKeep = 7;

    private readonly Lock _lock = new();
    private readonly Queue<LogEntry> _entries = new();
    private readonly TimeProvider _time;
    private readonly string _zone;

    public AppLog(string dataFolder, TimeProvider? time = null)
    {
        Folder = Path.Combine(dataFolder, "logs");
        _time = time ?? TimeProvider.System;
        // Windowsでの名前（Tokyo Standard Time）は、広く使われる名前（Asia/Tokyo）に直す
        var id = _time.LocalTimeZone.Id;
        _zone = TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
        DeleteOld();
    }

    public string Folder { get; }

    public IReadOnlyList<LogEntry> Entries { get { lock (_lock) return [.. _entries]; } }

    public void Info(string text) => Write(LogLevel.Info, OneLine(text));
    public void Warning(string text, Exception? ex = null) => Write(LogLevel.Warning, ex is null ? OneLine(text) : $"{OneLine(text)} {Summarize(ex)}");
    public void Error(string text, Exception ex) => Write(LogLevel.Error, $"{OneLine(text)} {Describe(ex)}");

    /// <summary>この記録があった日のファイルは、自動では消さない。</summary>
    public void Fatal(string text, Exception ex) => Write(LogLevel.Fatal, $"{OneLine(text)} {Describe(ex)}");

    // このアプリの例外の文は、画面に出すための日本語なので書かない。どこで起きたかは、呼び出しの記録で分かる
    private static string Name(Exception ex) =>
        ex is AggregateException || ex.GetType().Assembly == typeof(AppLog).Assembly ? ex.GetType().ToString() : $"{ex.GetType()}: {OneLine(ex.Message)}";

    // 商品名やフォルダ名に改行が入っていても、別の記録に見えないようにする
    private static string OneLine(string text) => string.Concat(text.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c));

    // 商品名などに「] FATAL 」が入っていることがあるため、行の先頭の形で見分ける
    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} [+-]\d\d:\d\d \[[^\]]*\] FATAL ")]
    private static partial Regex FatalLine();

    // AggregateExceptionには、原因が複数入っていることがある
    private static IEnumerable<Exception> Causes(Exception ex) =>
        ex is AggregateException all ? all.InnerExceptions : ex.InnerException is { } inner ? [inner] : [];

    private static string Summarize(Exception ex) => Name(ex) + string.Concat(Causes(ex).Select(cause => $" ---> {Summarize(cause)}"));

    private static string Describe(Exception ex)
    {
        var inner = string.Concat(Causes(ex).Select(cause => $"{Environment.NewLine} ---> {Describe(cause)}{Environment.NewLine}   --- End of inner exception ---"));
        var stack = ex.StackTrace is { } trace ? Environment.NewLine + trace : "";
        return Name(ex) + inner + stack;
    }

    private void Write(LogLevel level, string text)
    {
        lock (_lock)
        {
            var entry = new LogEntry(_time.GetLocalNow(), _zone, level, text);
            _entries.Enqueue(entry);
            if (_entries.Count > MaxEntries) _entries.Dequeue();
            Append(entry);
        }
    }

    private void Append(LogEntry entry)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, $"{entry.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log"), entry + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 空き容量がないときなど。画面用の記録は残る
        }
    }

    /// <summary>このクラスが付けた名前のファイルだけを、日付で判断して消す。重大なエラーがあった日のものは残す。</summary>
    private void DeleteOld()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var path in Directory.GetFiles(Folder, "*.log"))
            {
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && day < _time.GetLocalNow().Date.AddDays(-DaysToKeep)
                    && !File.ReadLines(path).Any(line => FatalLine().IsMatch(line))) File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 次の起動でもう一度試す
        }
    }
}
