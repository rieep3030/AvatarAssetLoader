using System.Collections.ObjectModel;
using AssetLoader.Core.Packages;
using AssetLoader.Core.Unity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetLoader.ViewModels;

public sealed record QueueItem(UnityPackage Package)
{
    public string Name => Package.Name;
    public string FilePath => Package.FilePath;
    public string Size => $"{Package.Length / 1024d / 1024d:0.0} MB";
}

/// <param name="Project">nullはOSの関連付けで開くことを表す。</param>
public sealed record Destination(UnityProject? Project)
{
    public string Label => Project is null ? "関連付けで開く（Unityが1つのとき）" : $"{Project.Name}　（Unity {Project.Version}）";
}

/// <summary>インポートリストと、Unityへの受け渡し。</summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly IShell _shell;
    private readonly UnityBridge _bridge;
    private readonly ProjectList _projects;
    private readonly string _tempFolder;
    private readonly TimeSpan _timeout;
    private CancellationTokenSource? _running;
    private MergePlan? _plan;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private Destination? _selectedDestination;
    [ObservableProperty] private string _connection = "";
    [ObservableProperty] private bool _canInstall;
    [ObservableProperty] private bool _canUninstall;
    [ObservableProperty] private string _message = "";

    /// <summary>ドラッグで渡せる状態になったファイル。リストが変わると作り直しになる。</summary>
    [ObservableProperty] private string? _readyFile;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddFilesCommand), nameof(RemoveCommand), nameof(MoveUpCommand), nameof(ClearCommand),
        nameof(AddProjectCommand), nameof(RemoveProjectCommand), nameof(InstallCommand), nameof(UninstallCommand), nameof(ImportCommand), nameof(PrepareDragCommand))]
    private bool _isBusy;

    public ImportViewModel(IShell shell, string dataFolder, UnityBridge? bridge = null, TimeSpan? timeout = null)
    {
        _shell = shell;
        _bridge = bridge ?? new UnityBridge();
        _projects = new ProjectList(Path.Combine(dataFolder, "projects.json"));
        _tempFolder = Path.Combine(dataFolder, "temp");
        _timeout = timeout ?? TimeSpan.FromSeconds(30);

        PackageMerger.DeleteOld(_tempFolder);
        Destinations = [.. _projects.Load().Select(p => new Destination(p)), new Destination(null)];
        SelectedDestination = Destinations[0];
    }

    public ObservableCollection<QueueItem> Queue { get; } = [];
    public ObservableCollection<string> Conflicts { get; } = [];
    public ObservableCollection<Destination> Destinations { get; }

    public bool HasQueue => Queue.Count > 0;
    public bool HasConflicts => Conflicts.Count > 0;
    public bool IsProject => SelectedDestination?.Project is not null;
    public string QueueLabel => $"インポートリスト　{Queue.Count}件";
    public string ImportLabel => Queue.Count > 1 ? $"{Queue.Count}件を結合して読み込む" : "読み込む";
    public string InstallPath => UnityBridge.ScriptRelativePath;

    private bool NotBusy => !IsBusy;
    private bool CanImport => !IsBusy && HasQueue;

    // ---- リスト

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task AddFiles()
    {
        var paths = await _shell.PickPackagesAsync();
        if (paths.Count == 0) return;
        IsOpen = true; // 確認中の表示と、追加できなかった理由を見せる
        await AddPathsAsync(paths);
    }

    public Task AddPathsAsync(IReadOnlyList<string> paths) => RunAsync("ファイルを確認しています…", async ct =>
    {
        var errors = new List<string>();
        foreach (var path in paths)
        {
            if (Queue.Any(q => string.Equals(q.FilePath, path, StringComparison.OrdinalIgnoreCase))) continue;
            if (!path.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"「{Path.GetFileName(path)}」はunitypackageではないため、追加しませんでした。");
                continue;
            }
            try
            {
                Queue.Add(new QueueItem(await PackageReader.ReadAsync(path, ct)));
            }
            catch (PackageException ex)
            {
                errors.Add(ex.Message);
            }
            finally
            {
                QueueChanged();
            }
        }
        return string.Join("\n", errors);
    });

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Remove(QueueItem item)
    {
        Queue.Remove(item);
        QueueChanged();
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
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
            var reason = c.Kind == ConflictKind.DifferentContent ? "同じアセットで内容か保存先が違います" : "別のアセットが同じ保存先を使います";
            Conflicts.Add($"{c.Path}\n{reason}（{string.Join("、", c.Packages)}）→ {c.Winner} を使います");
        }

        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(QueueLabel));
        OnPropertyChanged(nameof(ImportLabel));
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

    /// <summary>Unityの起動や終了を反映する。画面を開いている間、定期的に呼ばれる。</summary>
    public void RefreshConnection()
    {
        if (SelectedDestination?.Project is not { } project)
        {
            Connection = "Windowsが選んだUnityで開きます。複数開いている場合は、別のプロジェクトに入ることがあります。";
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
                BridgeState.NotInstalled => "連携スクリプトがまだありません。追加すると、このプロジェクトを指定して読み込めます。",
                BridgeState.Outdated => "連携スクリプトの内容がこのツールのものと違います。更新してください。",
                _ => _bridge.IsConnected(project) ? "接続済み" : "Unityと接続していません。プロジェクトを開くか、開いている場合はUnityの画面を一度クリックしてください。",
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
        if (await _shell.PickFolderAsync() is not { } folder) return;
        if (UnityProject.TryOpen(folder) is not { } project)
        {
            Message = "Unityプロジェクトではありません。AssetsとProjectSettingsが入っているフォルダを選んでください。";
            return;
        }

        var existing = Destinations.FirstOrDefault(d => string.Equals(d.Project?.FolderPath, project.FolderPath, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new Destination(project);
            Destinations.Insert(Destinations.Count - 1, existing);
            SaveProjects();
        }
        SelectedDestination = existing;
    }

    /// <summary>一覧から外すだけで、プロジェクトのファイルには触れない。</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void RemoveProject()
    {
        if (SelectedDestination is not { Project: not null } target) return;
        SelectedDestination = Destinations.First(d => d != target);
        Destinations.Remove(target);
        SaveProjects();
    }

    private void SaveProjects() => _projects.Save(Destinations.Select(d => d.Project).OfType<UnityProject>());

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Install() => ChangeBridge(_bridge.Install, "連携スクリプトを追加しました。Unityの画面を一度クリックすると、読み込まれて接続されます。");

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Uninstall() => ChangeBridge(_bridge.Uninstall, "連携スクリプトを取り外しました。");

    private void ChangeBridge(Action<UnityProject> action, string done)
    {
        if (SelectedDestination?.Project is not { } project) return;
        try
        {
            action(project);
            Message = done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"プロジェクトを変更できませんでした。（{ex.Message}）";
        }
        RefreshConnection();
    }

    // ---- 読み込み

    [RelayCommand] private void Open() { RefreshConnection(); IsOpen = true; }
    [RelayCommand] private void Close() { _running?.Cancel(); IsOpen = false; }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task Import() => RunAsync("読み込みの準備をしています…", async ct =>
    {
        var project = SelectedDestination?.Project;
        if (project is not null && !_bridge.IsConnected(project))
        {
            RefreshConnection();
            return "Unityと接続していないため、読み込めません。ドラッグで渡すこともできます。";
        }

        var file = await PrepareAsync(ct);
        if (project is null)
            return await _shell.LaunchFileAsync(file) ? "Unityで開きました。" : "開けませんでした。unitypackageの関連付けを確認してください。";

        Message = "Unityの応答を待っています…";
        return await _bridge.SendAsync(project, file, _timeout, ct)
            ? $"{project.Name} に渡しました。Unityのインポート画面で内容を確認してください。"
            : "Unityが応答しなかったため、取り消しました。再生中やコンパイル中でないか確認して、もう一度試してください。";
    });

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task PrepareDrag() => RunAsync("ファイルを準備しています…", async ct =>
    {
        await PrepareAsync(ct);
        return "";
    });

    private async Task<string> PrepareAsync(CancellationToken ct) =>
        ReadyFile ??= await PackageMerger.MergeAsync(_plan!, _tempFolder, ct);

    /// <summary>時間のかかる処理を1つずつ実行し、返された文を画面に出す。</summary>
    private async Task RunAsync(string progress, Func<CancellationToken, Task<string>> work)
    {
        if (IsBusy) return;
        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        Message = progress;
        try
        {
            Message = await work(cts.Token);
        }
        catch (OperationCanceledException)
        {
            Message = "取り消しました。";
        }
        catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
        {
            Message = ex.Message;
        }
        finally
        {
            _running = null;
            IsBusy = false;
        }
    }
}
