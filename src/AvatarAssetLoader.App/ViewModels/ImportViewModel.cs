using System.Collections.ObjectModel;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Packages;
using AvatarAssetLoader.Core.Unity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvatarAssetLoader.ViewModels;

public sealed record QueueItem(UnityPackage Package)
{
    public string Name => Package.Name;
    public string FilePath => Package.FilePath;
    public string Size => FileSize.Format(Package.Length);
}

/// <param name="project">nullはOSの関連付けで開くことを表す。</param>
public sealed partial class Destination(UnityProject? project) : ObservableObject
{
    public UnityProject? Project { get; } = project;
    public string Label => Project is null ? "関連付けで開く（Unityの単独起動時）" : $"{Project.Name}　（Unity {Project.Version}）";

    /// <summary>読み上げに使う名前。</summary>
    public string SpokenLabel => IsRunning ? $"{Label}、起動中" : Label;

    public string? Location => Project?.FolderPath;

    /// <summary>起動中のUnityのプロセス番号。起動していなければnull。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(SpokenLabel))]
    private int? _processId;

    public bool IsRunning => ProcessId is not null;
}

/// <summary>インポートリストと、Unityへの受け渡し。</summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly IShell _shell;
    private readonly UnityBridge _bridge;
    private readonly ProjectList _projects;
    private readonly AppLog _log;
    private readonly string _tempFolder;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _connectTimeout;
    private readonly UnityDetector _detector;
    private readonly string _settingsPath;
    private readonly BridgeSettings _settings;
    private readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase); // 今回の起動中に一覧から外したもの
    private TaskCompletionSource<bool>? _answer;
    private Task? _detecting; // 実行中の検知
    private bool _isReverting;
    private readonly List<string> _waiting = []; // 処理の途中で渡されたファイル。終わったら追加する
    private CancellationTokenSource? _running;
    private MergePlan? _plan;
    private string _keepMessage = "";

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    private Destination? _selectedDestination;

    /// <summary>連携スクリプトの追加を尋ねる文。空でない間、確認を表示する。</summary>
    [ObservableProperty] private string _installQuestion = "";
    [ObservableProperty] private bool _rememberAnswer;
    [ObservableProperty] private bool _autoInstall;

    /// <summary>「確認せずに追加・更新する」を保存できなかった理由。</summary>
    [ObservableProperty] private string _autoInstallError = "";
    [ObservableProperty] private string _connection = "";
    [ObservableProperty] private bool _canInstall;
    [ObservableProperty] private bool _canUninstall;
    [ObservableProperty] private string _message = "";

    /// <summary>処理の途中で渡されたファイルがあることの案内。</summary>
    [ObservableProperty] private string _waitingNote = "";

    /// <summary>ドラッグで渡せる状態になったファイル。リストが変わると作り直しになる。</summary>
    [ObservableProperty] private string? _readyFile;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddFilesCommand), nameof(RemoveCommand), nameof(MoveUpCommand), nameof(ClearCommand),
        nameof(AddProjectCommand), nameof(RemoveProjectCommand), nameof(InstallCommand), nameof(UninstallCommand), nameof(ImportCommand), nameof(PrepareDragCommand))]
    private bool _isBusy;

    public ImportViewModel(IShell shell, string dataFolder, AppLog log, UnityBridge? bridge = null, UnityDetector? detector = null, TimeSpan? timeout = null)
    {
        (_shell, _log) = (shell, log);
        _bridge = bridge ?? new UnityBridge();
        _projects = new ProjectList(Path.Combine(dataFolder, "projects.json"));
        _detector = detector ?? new UnityDetector();
        _settingsPath = Path.Combine(dataFolder, "bridge.json");
        _settings = BridgeSettings.Load(_settingsPath);
        _autoInstall = _settings.AutoInstall;
        _tempFolder = Path.Combine(dataFolder, "temp");
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _connectTimeout = timeout ?? TimeSpan.FromMinutes(3);

        PackageMerger.DeleteOld(_tempFolder);
        Destinations = [.. _projects.Load().Select(p => new Destination(p)), new Destination(null)];
        SelectedDestination = Destinations[0];
    }

    public ObservableCollection<QueueItem> Queue { get; } = [];
    public ObservableCollection<string> Conflicts { get; } = [];
    /// <summary>スクリプトやプロジェクト設定を含むパッケージ。</summary>
    public ObservableCollection<string> Notices { get; } = [];
    public ObservableCollection<Destination> Destinations { get; }

    public bool HasQueue => Queue.Count > 0;
    public bool HasConflicts => Conflicts.Count > 0;
    public bool HasNotices => Notices.Count > 0;
    public bool IsProject => SelectedDestination?.Project is not null;
    public string QueueLabel => $"インポートリスト　{Queue.Count}件";
    public string ImportLabel => Queue.Count > 1 ? $"{Queue.Count}件を結合して読み込む" : "読み込む";
    public string InstallPath => UnityBridge.ScriptRelativePath;

    private bool NotBusy => !IsBusy;
    private bool CanPrepare => !IsBusy && HasQueue;
    private bool CanImport => CanPrepare && SelectedDestination is not null;

    // ---- リスト

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task AddFiles()
    {
        var paths = await _shell.PickPackagesAsync();
        if (paths.Count == 0) return;
        await Open(); // 確認中の表示と、追加できなかった理由を見せる
        await AddPathsAsync(paths);
    }

    public Task AddPathsAsync(IReadOnlyList<string> paths)
    {
        if (!IsBusy) return AddNowAsync(paths);
        _waiting.AddRange(paths);
        WaitingNote = $"処理が完了すると、{_waiting.Count}件のファイルを追加します。";
        _log.Info($"Packages are waiting for the current operation. count={_waiting.Count}");
        return Task.CompletedTask;
    }

    private Task AddNowAsync(IReadOnlyList<string> paths) => RunAsync("ファイルを確認しています…", "Adding packages", async ct =>
    {
        var before = _keepMessage;
        _keepMessage = "";
        var errors = new List<string>();
        try
        {
            foreach (var path in paths) await AddAsync(path);
        }
        finally
        {
            QueueChanged(); // 途中で止まっても、リストに入った分と計画をそろえる
        }
        // 多いと、下のボタンを押し出してしまう
        const int maxShown = 5;
        if (errors.Count > maxShown) errors = [.. errors.Take(maxShown), $"ほか{errors.Count - maxShown}件も追加できませんでした。"];
        return string.Join("\n", errors.Prepend(before).Where(m => m.Length > 0));

        async Task AddAsync(string path)
        {
            var listed = Queue.FirstOrDefault(q => string.Equals(q.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (listed is not null && new FileInfo(path) is { Exists: true } now && now.Length == listed.Package.Length && now.LastWriteTimeUtc == listed.Package.LastWriteTimeUtc) return;
            if (!path.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase))
            {
                _log.Warning($"Not a unitypackage. file=\"{Path.GetFileName(path)}\"");
                errors.Add($"「{Path.GetFileName(path)}」は.unitypackageファイルではないため、追加できません。");
                return;
            }
            try
            {
                var item = new QueueItem(await PackageReader.ReadAsync(path, ct));
                // 追加した後に書き出し直したファイルは、同じ順番のまま入れ替える
                if (listed is not null) Queue[Queue.IndexOf(listed)] = item;
                else Queue.Add(item);
                _log.Info($"Package added to the import list. file=\"{Path.GetFileName(path)}\"");
                OnPropertyChanged(nameof(QueueLabel));
            }
            catch (PackageException ex)
            {
                _log.Warning($"Failed to read the package. file=\"{Path.GetFileName(path)}\"", ex);
                errors.Add(ex.Message);
            }
        }
    });

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Remove(QueueItem item)
    {
        Queue.Remove(item);
        QueueChanged();
    }

    /// <summary>フォルダの中のファイルをリストから外す。アセットを削除したときに使う。</summary>
    /// <returns>外した数。</returns>
    public int RemoveUnder(string folder) => RemoveUnder(folder, _ => true);

    /// <summary>指定したフォルダ内で見つからなくなったファイルをリストから外す。</summary>
    public int RemoveMissing(string folder) => RemoveUnder(folder, q => !File.Exists(q.FilePath));

    private int RemoveUnder(string folder, Func<QueueItem, bool> condition)
    {
        var inside = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        var gone = Queue.Where(q => q.FilePath.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && condition(q)).ToList();
        if (gone.Count == 0) return 0;
        foreach (var item in gone) Queue.Remove(item);
        QueueChanged();
        _log.Info($"Packages removed from the import list with the asset. count={gone.Count}");
        return gone.Count;
    }

    private bool CanMoveUp(QueueItem? item) => NotBusy && item is not null && Queue.IndexOf(item) > 0;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp(QueueItem item)
    {
        var index = Queue.IndexOf(item);
        if (index <= 0) return;
        Queue.Move(index, index - 1);
        QueueChanged();
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Clear()
    {
        Queue.Clear();
        QueueChanged();
    }

    private void QueueChanged()
    {
        ReadyFile = null;
        Message = "";
        _plan = HasQueue ? MergePlan.Create(Queue.Select(q => q.Package).ToList()) : null;

        Conflicts.Clear();
        foreach (var c in _plan?.Conflicts ?? [])
        {
            var reason = c.Kind == ConflictKind.DifferentContent ? "同じアセットの内容または保存先が異なります" : "異なるアセットの保存先が重複しています";
            Conflicts.Add($"{c.Path}\n{reason}（{string.Join("、", c.Packages)}）→ {c.Winner} を優先します");
        }

        Notices.Clear();
        foreach (var n in _plan?.Notices ?? [])
        {
            var parts = new[] { n.Scripts > 0 ? $"スクリプト{n.Scripts}件" : null, n.Settings > 0 ? $"プロジェクト設定{n.Settings}件" : null };
            Notices.Add($"{n.Package}（{string.Join("、", parts.OfType<string>())}）");
        }

        OnPropertyChanged(nameof(HasNotices));
        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(QueueLabel));
        OnPropertyChanged(nameof(ImportLabel));
        MoveUpCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        PrepareDragCommand.NotifyCanExecuteChanged();
    }

    // ---- 読み込み先

    partial void OnSelectedDestinationChanged(Destination? value)
    {
        Message = "";
        OnPropertyChanged(nameof(IsProject));
        RefreshConnection();
    }

    partial void OnAutoInstallChanged(bool value)
    {
        if (_isReverting) return;
        _settings.AutoInstall = value;
        try
        {
            _settings.Save(_settingsPath);
            AutoInstallError = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("Failed to save the bridge settings.", ex);
            _settings.AutoInstall = !value;
            AutoInstallError = $"設定を保存できませんでした。{ex.Message}";
            // 切り替えの途中で戻しても、画面には反映されない
            Dispatcher.UIThread.Post(() =>
            {
                _isReverting = true;
                AutoInstall = _settings.AutoInstall;
                _isReverting = false;
            });
        }
    }

    /// <summary>起動中のUnityを調べ、開いているプロジェクトを一覧へ加える。</summary>
    /// <remarks>検知の途中で呼ばれたら、その結果を待つ。</remarks>
    public async Task DetectAsync()
    {
        var detecting = _detecting ??= DetectNowAsync();
        await detecting;
        if (_detecting == detecting) _detecting = null;
        if (!IsBusy) RefreshConnection();
    }

    private async Task DetectNowAsync()
    {
        try
        {
            var running = await Task.Run(_detector.Find);
            var added = false;
            foreach (var unity in running.Where(r => !_hidden.Contains(r.Project.FolderPath) && FindDestination(r.Project) is null))
            {
                Destinations.Insert(Destinations.Count - 1, new Destination(unity.Project));
                added = true;
            }
            foreach (var d in Destinations.Where(d => d.Project is not null))
                d.ProcessId = running.FirstOrDefault(r => r.Project.IsSameFolder(d.Project!))?.ProcessId;
            if (added) TrySaveProjects();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // 検知できなくても、「プロジェクトを追加」からの手動の操作は続けられる
        }
    }

    private Destination? FindDestination(UnityProject project) => Destinations.FirstOrDefault(d => d.Project?.IsSameFolder(project) == true);

    // 選択中のプロジェクトが起動していなければ選び直す。複数起動しているときは、取り違えを防ぐため利用者に選んでもらう
    private void ChooseRunning()
    {
        if (SelectedDestination is { IsRunning: true }) return;
        var running = Destinations.Where(d => d.IsRunning).ToList();
        if (running.Count == 0) return;
        var message = Message; // 自動で選ぶときは、追加できなかった理由などを消さない
        SelectedDestination = running.Count == 1 ? running[0] : null;
        Message = message;
    }

    /// <summary>Unityの起動や終了を反映する。画面を開いている間、定期的に呼ばれる。</summary>
    public void RefreshConnection()
    {
        if (SelectedDestination is null)
        {
            Connection = "Unityが複数起動しています。読み込み先を選んでください。";
            CanInstall = CanUninstall = false;
            return;
        }
        if (SelectedDestination.Project is not { } project)
        {
            Connection = "Windowsで関連付けられたUnityで開きます。Unityを複数起動していると、意図しないプロジェクトに読み込まれる場合があります。";
            CanInstall = CanUninstall = false;
            return;
        }
        try
        {
            var state = _bridge.GetState(project);
            CanInstall = state != BridgeState.Installed;
            CanUninstall = state != BridgeState.NotInstalled;
            Connection = state switch
            {
                BridgeState.NotInstalled when _settings.IsExcluded(project) => "連携スクリプトを取り外したプロジェクトです。自動では追加しません。",
                BridgeState.NotInstalled => "連携スクリプトはまだ追加されていません。読み込むときに追加できます。",
                BridgeState.Outdated => "連携スクリプトの更新が必要です。読み込むときに更新できます。",
                _ => _bridge.IsConnected(project) ? "接続済み" : "Unityに接続できません。プロジェクトを開いてください。すでに開いている場合は、Unityのウィンドウを一度クリックしてください。",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CanInstall = CanUninstall = false;
            Connection = $"プロジェクトを確認できません。（{ex.Message}）";
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task AddProject()
    {
        if (await _shell.PickFolderAsync("Unityプロジェクトのフォルダを選ぶ") is not { } folder) return;
        if (UnityProject.TryOpen(folder) is not { } project)
        {
            _log.Warning($"Not a Unity project. path=\"{folder}\"");
            Message = "Unityプロジェクトではありません。AssetsとProjectSettingsの両方を含むフォルダを選んでください。";
            return;
        }

        _hidden.Remove(project.FolderPath);
        var saved = true;
        var existing = FindDestination(project);
        if (existing is null)
        {
            existing = new Destination(project);
            Destinations.Insert(Destinations.Count - 1, existing);
            saved = TrySaveProjects();
        }
        SelectedDestination = existing;
        await DetectAsync();
        if (!saved) Message = NotSaved;
    }

    /// <summary>一覧から外すだけで、プロジェクトのファイルには触れない。</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void RemoveProject()
    {
        if (SelectedDestination is not { Project: not null } target) return;
        _hidden.Add(target.Project.FolderPath);
        SelectedDestination = Destinations.First(d => d != target);
        Destinations.Remove(target);
        if (!TrySaveProjects()) Message = NotSaved;
    }

    private const string NotSaved = "プロジェクト一覧を保存できませんでした。変更はアプリを終了するまで有効です。";

    private bool TrySaveProjects()
    {
        try
        {
            _projects.Save(Destinations.Select(d => d.Project).OfType<UnityProject>());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("Failed to save the project list.", ex);
            return false;
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Install()
    {
        ChangeBridge(_bridge.Install, excluded: false, "連携スクリプトを追加しました！ Unityがスクリプトを読み込むと接続されます。");
        if (SelectedDestination?.ProcessId is { } pid) UnityBridge.BringToFront(pid);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Uninstall() => ChangeBridge(_bridge.Uninstall, excluded: true, "連携スクリプトを取り外しました。このプロジェクトには自動で追加しません。");

    private void ChangeBridge(Action<UnityProject> action, bool excluded, string done)
    {
        if (SelectedDestination?.Project is not { } project) return;
        try
        {
            action(project);
            _settings.SetExcluded(project, excluded);
            _settings.Save(_settingsPath);
            _log.Info($"Bridge script {(excluded ? "removed" : "installed")}. project=\"{project.Name}\"");
            Message = done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error($"Failed to change the project. project=\"{project.Name}\"", ex);
            Message = $"プロジェクトを変更できませんでした。（{ex.Message}）";
        }
        RefreshConnection();
    }

    // ---- 読み込み

    [RelayCommand]
    private async Task Open()
    {
        IsOpen = true;
        RefreshConnection();
        await DetectAsync();
        ChooseRunning();
    }

    [RelayCommand]
    private void Close()
    {
        ForgetWaiting();
        _running?.Cancel();
        IsOpen = false;
        if (!IsBusy) Message = ""; // 次に開いたときに、今回の結果を残さない
    }

    private void ForgetWaiting()
    {
        _waiting.Clear();
        WaitingNote = "";
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task Import() => RunAsync("読み込みの準備をしています…", "Import", async ct =>
    {
        var project = SelectedDestination?.Project;
        if (project is not null && await ConnectAsync(project, SelectedDestination!, ct) is { } problem)
        {
            RefreshConnection();
            return problem;
        }

        var file = await PrepareAsync(ct);
        if (project is null)
        {
            if (await _shell.LaunchFileAsync(file))
            {
                _log.Info($"Package opened with the associated app. files={Queue.Count}");
                return "Unityで開きました！";
            }
            _log.Warning("Failed to open the package with the associated app.");
            return "ファイルを開けませんでした。拡張子 .unitypackage の関連付けを確認してください。";
        }

        Message = "Unityの応答を待っています…";
        var result = await _bridge.SendAsync(project, file, _timeout, ct);
        if (result == SendResult.Opened) _log.Info($"Package sent to Unity. project=\"{project.Name}\" files={Queue.Count}");
        else _log.Warning($"Package was not opened in Unity. result={result} project=\"{project.Name}\"");
        return result switch
        {
            SendResult.Opened => $"「{project.Name}」に送信しました！ Unityのインポート画面で内容を確認してください。",
            SendResult.FileNotFound => "Unityでファイルが見つかりませんでした。ファイルを移動していないか確認して、もう一度お試しください。",
            SendResult.Unconfirmed => $"「{project.Name}」に送信しましたが、結果を取得できませんでした。Unityのインポート画面が表示されているか確認してください。",
            _ => "Unityから応答がなかったため、中止しました。再生中やコンパイル中でないか確認して、もう一度お試しください。",
        };
    });

    /// <summary>必要なら連携スクリプトを追加し、接続できるまで待つ。</summary>
    /// <returns>読み込めない理由。接続できればnull。</returns>
    private async Task<string?> ConnectAsync(UnityProject project, Destination destination, CancellationToken ct)
    {
        const string useDrag = "「ドラッグで渡す」からも読み込めます。";

        var state = _bridge.GetState(project);
        if (state == BridgeState.Installed && _bridge.IsConnected(project)) return null;
        if (state == BridgeState.NotInstalled && _settings.IsExcluded(project))
        {
            _log.Warning($"Import stopped. The bridge script was removed by the user. project=\"{project.Name}\"");
            return $"連携スクリプトを取り外したプロジェクトです。「連携スクリプトを追加」を押すと使えます。{useDrag}";
        }

        await DetectAsync();
        if (destination.ProcessId is not { } pid)
        {
            _log.Warning($"Import stopped. The project is not running. project=\"{project.Name}\"");
            return $"Unityで「{project.Name}」を開いてから、もう一度お試しください。";
        }

        if (state != BridgeState.Installed)
        {
            if (!AutoInstall && !await AskInstallAsync(project, state, ct))
            {
                _log.Info($"Import stopped. The bridge script was not allowed. project=\"{project.Name}\"");
                return $"読み込みをキャンセルしました。{useDrag}";
            }
            _bridge.Install(project);
            _log.Info($"Bridge script installed. project=\"{project.Name}\"");
            RefreshConnection();
        }

        Message = "Unityが連携スクリプトを読み込むのを待っています…";
        UnityBridge.BringToFront(pid);
        if (await _bridge.WaitForConnectionAsync(project, _connectTimeout, ct)) return null;
        _log.Warning($"Import stopped. Unity did not load the bridge script. project=\"{project.Name}\"");
        return $"連携スクリプトの読み込みを確認できませんでした。UnityのConsoleでエラーを確認してください。{useDrag}";
    }

    private async Task<bool> AskInstallAsync(UnityProject project, BridgeState state, CancellationToken ct)
    {
        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RememberAnswer = false;
        InstallQuestion = state == BridgeState.Outdated
            ? $"「{project.Name}」の連携スクリプトを更新しますか？"
            : $"「{project.Name}」に連携スクリプトを追加しますか？";
        try
        {
            var yes = await _answer.Task.WaitAsync(ct);
            if (yes && RememberAnswer) AutoInstall = true;
            return yes;
        }
        finally
        {
            InstallQuestion = "";
            _answer = null;
        }
    }

    [RelayCommand] private void AnswerInstall(bool yes) => _answer?.TrySetResult(yes);

    [RelayCommand(CanExecute = nameof(CanPrepare))]
    private Task PrepareDrag() => RunAsync("ファイルを準備しています…", "Preparing for dragging", async ct =>
    {
        await PrepareAsync(ct);
        return "";
    });

    private async Task<string> PrepareAsync(CancellationToken ct)
    {
        // 結合済みのファイルは使い回す。1件だけのときは元のファイルなので、渡す直前に毎回確かめる
        if (Queue.Count > 1 && ReadyFile is { } ready && File.Exists(ready)) return ready;
        ReadyFile = null;
        return ReadyFile = await PackageMerger.MergeAsync(_plan!, _tempFolder, ct);
    }

    /// <summary>時間のかかる処理を1つずつ実行し、返された文を画面に出す。</summary>
    /// <param name="name">ログに書く、処理の名前。</param>
    private async Task RunAsync(string progress, string name, Func<CancellationToken, Task<string>> work)
    {
        if (IsBusy) return;
        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Message = progress;
        _log.Info($"{name} started.");
        try
        {
            Message = await work(cts.Token);
        }
        catch (OperationCanceledException)
        {
            _log.Info($"{name} canceled.");
            Message = IsOpen ? "キャンセルしました。" : "";
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            _log.Error($"{name} failed.", ex);
            Message = ex.Message;
        }
        finally
        {
            _running = null;
            IsBusy = false;
        }

        if (_waiting.Count == 0) return;
        var paths = _waiting.ToList();
        ForgetWaiting();
        _keepMessage = Message; // 追加の結果で、今の結果を消さない
        await AddNowAsync(paths);
    }
}
