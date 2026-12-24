using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AssetLoader.Core;

public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Text)
{
    public override string ToString() =>
        $"{Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {Level switch { LogLevel.Info => "情報", LogLevel.Warning => "注意", _ => "エラー" }}　{Text}";
}

/// <summary>不具合を調べるための記録。画面用に新しいものを覚え、設定に応じて日ごとのファイルにも残す。</summary>
/// <remarks>認証情報とUnityの起動引数は渡さないこと。記録できないことを理由に、元の処理を止めない。</remarks>
public sealed class AppLog
{
    private const int MaxEntries = 1000;
    private const int DaysToKeep = 7;

    private readonly Lock _lock = new();
    private readonly Queue<LogEntry> _entries = new();
    private readonly string _settingsPath;
    private readonly Func<DateTime> _now;

    public AppLog(string dataFolder, Func<DateTime>? now = null)
    {
        Folder = Path.Combine(dataFolder, "logs");
        _settingsPath = Path.Combine(dataFolder, "log.json");
        _now = now ?? (() => DateTime.Now);
        WritesFile = LoadSettings();
        DeleteOld();
    }

    private sealed record Settings(bool WritesFile);

    public string Folder { get; }

    /// <summary>ファイルにも残すか。</summary>
    public bool WritesFile { get; private set; }

    /// <summary>記録が加わったとき。どのスレッドからも呼ばれる。</summary>
    public event Action<LogEntry>? Added;

    public IReadOnlyList<LogEntry> Entries { get { lock (_lock) return [.. _entries]; } }

    public void Info(string text) => Write(LogLevel.Info, text);
    public void Warning(string text) => Write(LogLevel.Warning, text);
    public void Error(Exception ex) => Write(LogLevel.Error, ex.ToString());

    private void Write(LogLevel level, string text)
    {
        var entry = new LogEntry(_now(), level, text);
        lock (_lock)
        {
            _entries.Enqueue(entry);
            if (_entries.Count > MaxEntries) _entries.Dequeue();
            if (WritesFile) Append(entry);
        }
        Added?.Invoke(entry);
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

    /// <summary>画面用の記録を空にする。ファイルは消さない。</summary>
    public void Clear() { lock (_lock) _entries.Clear(); }

    /// <summary>ファイルに残すかどうかを変えて、保存する。</summary>
    public void SetWritesFile(bool value)
    {
        lock (_lock) WritesFile = value;
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        var working = _settingsPath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(new Settings(value)));
        File.Move(working, _settingsPath, overwrite: true);
    }

    private bool LoadSettings()
    {
        try
        {
            return !File.Exists(_settingsPath) || JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath))?.WritesFile == true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return false; // 止めていた可能性があるため、残さない側に倒す
        }
    }

    /// <summary>このクラスが付けた名前のファイルだけを、日付で判断して消す。</summary>
    private void DeleteOld()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var path in Directory.GetFiles(Folder, "*.log"))
            {
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && day < _now().Date.AddDays(-DaysToKeep)) File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 次の起動でもう一度試す
        }
    }
}
