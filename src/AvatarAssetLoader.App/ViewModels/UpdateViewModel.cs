using AvatarAssetLoader.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvatarAssetLoader.ViewModels;

public enum UpdateStep { Found, Downloading, Failed, Done }

/// <summary>アップデートの確認と、お知らせの画面。</summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly Updater _updater;
    private readonly string _settingsPath;
    private readonly AppVersion? _current;
    private readonly IShell _shell;
    private readonly AppLog _log;
    private readonly Func<bool> _isBusy;
    private readonly Func<bool> _isInSettings;
    private readonly Action<string> _install;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _download;
    private UpdateInfo? _found;
    private UpdateStep? _pendingResult;
    private bool _pendingFound;
    private string _checkResult = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFound), nameof(IsDownloading), nameof(IsFailed), nameof(IsDone), nameof(Heading), nameof(VersionLabel), nameof(Explanation), nameof(CanInstall), nameof(CanOpenPage), nameof(CanRetry))]
    private UpdateStep _step;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private IReadOnlyList<string> _notes = [];
    [ObservableProperty] private bool _checkOnStartup;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionLabel))]
    private string _previous = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    [NotifyPropertyChangedFor(nameof(Status))]
    private bool _isChecking;

    /// <param name="isInstalled">インストーラーで入れたものか。zipのexeは入れ替えず、配布ページを開く。</param>
    /// <param name="isBusy">設定以外の画面を開いているか、処理の途中か。その間はお知らせを出さず、入れ替えも始めない。</param>
    /// <param name="isInSettings">設定画面を開いているか。その間は、「更新を確認」を押したときだけお知らせを出す。</param>
    public UpdateViewModel(Updater updater, string settingsPath, string version, bool isInstalled, IShell shell, AppLog log, Func<bool> isBusy, Func<bool> isInSettings, Action<string>? install = null)
    {
        (_updater, _settingsPath, _shell, _log, _isBusy, _isInSettings, _install) = (updater, settingsPath, shell, log, isBusy, isInSettings, install ?? updater.StartInstaller);
        (Version, _current, IsInstalled) = (version, AppVersion.Parse(version), isInstalled);
        _checkOnStartup = UpdateSettings.Load(settingsPath).CheckOnStartup;
    }

    public string Version { get; }
    public bool IsInstalled { get; }

    public bool IsFound => Step == UpdateStep.Found;
    public bool IsDownloading => Step == UpdateStep.Downloading;
    public bool IsFailed => Step == UpdateStep.Failed;
    public bool IsDone => Step == UpdateStep.Done;
    public bool CanInstall => IsFound && IsInstalled;
    public bool CanOpenPage => IsFound && !IsInstalled;
    public bool CanRetry => IsFailed;

    public string Heading => Step switch
    {
        UpdateStep.Done => "アップデートが完了しました！",
        UpdateStep.Failed => "アップデートできませんでした",
        UpdateStep.Downloading => "アップデートしています…",
        _ => "アップデートを確認しました！"
    };
    public string VersionLabel => IsDone ? (Previous.Length > 0 ? $"{Previous} → {Version}" : Version)
        : _found is null ? $"現在のバージョン: {Version}" : $"{_found.Version}（現在は {Version}）";
    public string Explanation => IsInstalled
        ? "アップデート後、アプリは自動的に再起動します。登録データは保持されますが、インポートリストは空になります。"
        : "ZIP版は自動アップデートに対応していません。配布ページから最新版をダウンロードしてください。";

    /// <summary>設定画面に出す、確認の結果。</summary>
    public string Status
    {
        get
        {
            if (IsChecking) return "確認しています…";
            var last = UpdateSettings.Load(_settingsPath).LastChecked?.ToLocalTime();
            var date = last is null ? "まだ確認していません" : $"前回の確認: {(last.Value.Date == DateTime.Today ? "今日" : last.Value.ToString("M/d"))} {last.Value:H:mm}";
            return $"現在のバージョン: {Version}　{date}" + (_checkResult.Length > 0 ? $"　{_checkResult}" : "");
        }
    }

    /// <summary>起動したときに行う。前の更新の結果を出し、1日に1回、アップデートを確かめる。</summary>
    /// <param name="hasData">前から使っているか。初めて入れたときは、更新内容を出さない。</param>
    public async Task StartAsync(bool hasData)
    {
        _updater.Clean();
        if (_current is null) return; // 開発中に動かしたとき
        var settings = UpdateSettings.Load(_settingsPath);
        var (last, pending) = (AppVersion.Parse(settings.LastVersion), AppVersion.Parse(settings.Pending));
        if (settings.LastVersion != Version || settings.Pending is not null)
            Save(s => (s.LastVersion, s.Pending) = (Version, null));

        if (last != _current && (last is not null || hasData) && _current.CompareTo(last) > 0)
        {
            _log.Info($"App updated. from={settings.LastVersion ?? "unknown"} to={Version}");
            Notes = ReleaseNotes.Read(last, _current);
            Previous = last?.ToString() ?? "";
            if (Notes.Count > 0) Show(UpdateStep.Done);
        }
        else if (pending is not null && _current.CompareTo(pending) < 0)
        {
            _log.Warning($"Update was not installed. version={pending}");
            _updater.UseFull = true;
            Error = "アップデートできませんでした。現在のバージョンはそのまま使えます。";
            Show(UpdateStep.Failed);
        }

        if (settings.IsDue(DateTimeOffset.Now)) await CheckAsync(isManual: false);
    }

    private bool CanCheck => !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task Check() => CheckAsync(isManual: true);

    private async Task CheckAsync(bool isManual)
    {
        if (IsChecking) return;
        IsChecking = true;
        try
        {
            if (_current is null) throw new UpdateException("開発版ではアップデートを確認できません。");
            _found = await _updater.CheckAsync(_current, _closing.Token);
            Save(s => s.LastChecked = DateTimeOffset.Now);
            OnPropertyChanged(nameof(VersionLabel));
            _checkResult = _found is null ? "最新です！" : $"{_found.Version} にアップデートできます！";
            _log.Info($"Update checked. found={_found?.Version.ToString() ?? "none"}");
            if (_found is null) { _pendingFound = false; return; }
            Show(UpdateStep.Found, isManual);
        }
        catch (UpdateException ex)
        {
            // 自動で確かめたときは、使う人の操作ではないため、記録だけにする
            _log.Warning("Update check failed.", ex);
            _checkResult = isManual ? ex.Message : "";
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsChecking = false;
        }
    }

    // ---- お知らせ

    /// <summary>ほかの画面を開いていなければ出す。開いていれば、閉じるまで待つ。</summary>
    private void Show(UpdateStep step, bool isManual = false)
    {
        if (step == UpdateStep.Found) _pendingFound = true;
        else _pendingResult = step;
        ShowNext(isManual);
    }

    public void ShowWaiting() => ShowNext(false);

    private void ShowNext(bool isManual)
    {
        if (IsOpen || _isBusy() || (!isManual && _isInSettings())) return;
        if (_pendingResult is { } result)
        {
            _pendingResult = null;
            Step = result;
        }
        else if (_pendingFound && _found is not null)
        {
            _pendingFound = false;
            Step = UpdateStep.Found;
        }
        else return;
        if (!IsFailed) Error = "";
        IsOpen = true;
    }

    /// <summary>「後で」「閉じる」とEsc。ダウンロード中なら取り消す。</summary>
    [RelayCommand]
    private void Close()
    {
        if (IsDownloading)
        {
            _download?.Cancel();
            return;
        }
        IsOpen = false;
        // 更新内容などを出している間に見つかっていれば、続けて知らせる
        ShowWaiting();
    }

    [RelayCommand]
    private async Task OpenPage()
    {
        if (await _shell.OpenUrlAsync(new Uri(Updater.ReleasesUrl))) Close();
        else Error = "ブラウザを開けませんでした。";
    }

    /// <summary>「更新する」と「もう一度試す」。</summary>
    [RelayCommand]
    private async Task Install()
    {
        if (IsDownloading) return;
        _pendingFound = false;
        (Error, Progress, Step) = ("", 0, UpdateStep.Downloading);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _download = cancel;
        try
        {
            _found ??= await _updater.CheckAsync(_current!, cancel.Token) ?? throw new UpdateException("最新バージョンを使用しています！");
            OnPropertyChanged(nameof(VersionLabel));
            var version = _found.Version.ToString();
            var path = await _updater.DownloadAsync(_found, new Progress<double>(x => Progress = x), cancel.Token);
            if (_isBusy()) throw new UpdateException("ほかの処理が終わってから、もう一度お試しください。");
            Save(s => s.Pending = version);
            _log.Info($"Update started. version={version}");
            _install(path);
            _shell.Exit();
        }
        catch (OperationCanceledException)
        {
            if (_closing.IsCancellationRequested) return;
            Step = UpdateStep.Found;
            Close();
        }
        catch (UpdateException ex)
        {
            _found = null; // 再試行では配布状況を確認し直す
            _log.Error("Update failed.", ex);
            Save(s => s.Pending = null);
            Error = $"{ex.Message}現在のバージョンはそのまま使えます。";
            Step = UpdateStep.Failed;
        }
        finally
        {
            _download = null;
        }
    }

    // ---- 設定

    /// <summary>「起動時にアップデートを確認する」を保存した結果。保存できなければ理由、できれば空文字列を渡す。</summary>
    public event Action<string>? CheckOnStartupSaved;
    private bool _isReverting;

    partial void OnCheckOnStartupChanged(bool value)
    {
        if (_isReverting) return;
        var error = Save(s => s.CheckOnStartup = value);
        CheckOnStartupSaved?.Invoke(error is null ? "" : $"設定を保存できませんでした。{error}");
        if (error is null) return;
        // 切り替えの途中で戻しても、画面には反映されない
        Dispatcher.UIThread.Post(() =>
        {
            _isReverting = true;
            CheckOnStartup = !value;
            _isReverting = false;
        });
    }

    /// <returns>保存できなかった理由。保存できればnull。</returns>
    private string? Save(Action<UpdateSettings> change)
    {
        try
        {
            var settings = UpdateSettings.Load(_settingsPath);
            change(settings);
            settings.Save(_settingsPath);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning("Failed to save the update settings.", ex); // 次に開いたときに同じお知らせが出るだけなので、続ける
            return ex.Message;
        }
    }

    public void Dispose()
    {
        _closing.Cancel();
        _updater.Dispose();
    }
}
