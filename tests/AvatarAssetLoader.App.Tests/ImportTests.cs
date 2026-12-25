using AvatarAssetLoader.Core.Unity;
using AvatarAssetLoader.ViewModels;
using AvatarAssetLoader.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.AppTests;

public class ImportTests : AppTest
{
    private ImportViewModel MakeImport(Func<IEnumerable<(int, string)>>? running = null) =>
        new(Shell, DataFolder, Log, new UnityBridge(_ => true), new UnityDetector(running ?? (() => [])), TimeSpan.FromMilliseconds(300));

    private string MakeProject(string name)
    {
        var folder = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.Combine(folder, "Assets"));
        Directory.CreateDirectory(Path.Combine(folder, "ProjectSettings"));
        File.WriteAllText(Path.Combine(folder, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.22f1\n");
        return folder;
    }

    // 書き込みに使う仮の名前をフォルダでふさぎ、保存に失敗させる
    private void Block(string file) => Directory.CreateDirectory(Path.Combine(DataFolder, file + ".tmp"));

    [Fact]
    public Task 一覧を保存できなくても落ちずに知らせる() => OnUi(async () =>
    {
        var import = MakeImport();
        Block("projects.json");
        Shell.Folder = MakeProject("P");
        await import.AddProjectCommand.ExecuteAsync(null);
        Assert.Equal(Shell.Folder, import.SelectedDestination?.Location);
        Assert.Contains("保存できませんでした", import.Message);
        import.RemoveProjectCommand.Execute(null);
        Assert.Single(import.Destinations);
        Assert.Contains("保存できませんでした", import.Message);
    });

    [Fact]
    public Task 確認しない設定を保存できなければ元に戻して知らせる() => OnUi(async () =>
    {
        var import = MakeImport();
        Block("bridge.json");
        import.AutoInstall = true;
        await WaitUntil(() => !import.AutoInstall);
        Assert.Contains("保存できませんでした", import.AutoInstallError);
        Directory.Delete(Path.Combine(DataFolder, "bridge.json.tmp"));
        import.AutoInstall = true;
        Assert.Equal("", import.AutoInstallError);
        Assert.True(BridgeSettings.Load(Path.Combine(DataFolder, "bridge.json")).AutoInstall);
    });

    [Fact]
    public Task 書き出し直したファイルをもう一度渡すと読み直す() => OnUi(async () =>
    {
        var import = MakeImport();
        var a = MakePackage("a.unitypackage", (1, "Assets/a.png", "a"));
        await import.AddPathsAsync([a, MakePackage("b.unitypackage", (2, "Assets/b.png", "b"))]);
        MakePackage("a.unitypackage", (1, "Assets/a.png", "a"), (3, "Assets/c.png", "c"));
        await import.AddPathsAsync([a]);
        Assert.Equal(["a.unitypackage", "b.unitypackage"], import.Queue.Select(q => q.Name));
        Assert.Equal(2, import.Queue[0].Package.Assets.Count);
    });

    [Fact]
    public Task 追加できなかった理由は起動中のUnityを自動で選んでも残る() => OnUi(async () =>
    {
        var project = MakeProject("P");
        var import = MakeImport(() => [(1, $"-projectPath \"{project}\"")]);
        await import.AddPathsAsync([Path.Combine(Root, "x.txt")]);
        await import.OpenCommand.ExecuteAsync(null);
        Assert.Equal(project, import.SelectedDestination?.Location);
        Assert.Contains("x.txt", import.Message);
    });

    // 処理が始まった時点で1度だけ行う。小さいファイルはすぐに読み終わるため、後から呼ぶと間に合わないことがある
    private static void WhenBusy(ImportViewModel import, Action action)
    {
        import.PropertyChanged += Once;
        void Once(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(import.IsBusy) || !import.IsBusy) return;
            import.PropertyChanged -= Once;
            action();
        }
    }

    [Fact]
    public Task 処理の途中で渡されたファイルは終わってから追加する() => OnUi(async () =>
    {
        var import = MakeImport();
        var b = MakePackage("b.unitypackage", (2, "Assets/b.png", "b"));
        var note = "";
        WhenBusy(import, () =>
        {
            _ = import.AddPathsAsync([b, Path.Combine(Root, "x.txt")]);
            note = import.WaitingNote;
        });
        await import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/a.png", "a"))]);
        Assert.Contains("2件", note);
        Assert.Equal(["a.unitypackage", "b.unitypackage"], import.Queue.Select(q => q.Name));
        Assert.Contains("x.txt", import.Message);
        Assert.Equal("", import.WaitingNote);
    });

    [Fact]
    public Task 読み込みの途中で渡されても読み込みの結果を残す() => OnUi(async () =>
    {
        var import = MakeImport();
        await import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/a.png", "a"))]);
        var b = MakePackage("b.unitypackage", (2, "Assets/b.png", "b"));
        WhenBusy(import, () => _ = import.AddPathsAsync([b]));
        await import.ImportCommand.ExecuteAsync(null);
        Assert.Equal(2, import.Queue.Count);
        Assert.Equal("Unityで開きました！", import.Message);
    });

    [Fact]
    public Task 途中で画面を閉じたら待っているファイルは追加しない() => OnUi(async () =>
    {
        var import = MakeImport();
        var b = MakePackage("b.unitypackage", (2, "Assets/b.png", "b"));
        WhenBusy(import, () =>
        {
            _ = import.AddPathsAsync([b]);
            import.CloseCommand.Execute(null);
        });
        await import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/a.png", "a"))]);
        Assert.DoesNotContain(import.Queue, q => q.Name == "b.unitypackage");
        Assert.Equal("", import.WaitingNote);
    });

    [Fact]
    public Task 追加できないファイルが多くてもボタンが枠の中に収まる() => OnUi(async () =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        var window = new MainWindow { DataContext = main, Width = 980, Height = 600 };
        window.Show();
        await main.Import.OpenCommand.ExecuteAsync(null);
        await main.Import.AddPathsAsync(Enumerable.Range(1, 40).Select(i => Path.Combine(Root, $"{i}番目のとても長い名前のファイルなので折り返して表示されることがあります.txt")).ToArray());
        Assert.Contains("ほか35件", main.Import.Message);
        await WaitUntil(() => { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); return window.GetVisualDescendants().OfType<ImportDialog>().Any(d => d.IsEffectivelyVisible && d.Bounds.Height > 0); });
        window.UpdateLayout();
        var dialog = window.GetVisualDescendants().OfType<ImportDialog>().Single();
        var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "読み込む");
        var frame = dialog.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("dialog"));
        Assert.True(button.TranslatePoint(new Point(0, button.Bounds.Height), frame)!.Value.Y <= frame.Bounds.Height);

        main.Import.CloseCommand.Execute(null);
        await main.Import.OpenCommand.ExecuteAsync(null);
        Assert.Equal("", main.Import.Message);
        window.Close();
    });

    [Fact]
    public Task 検知の途中で読み込んでも起動中と分かる() => OnUi(async () =>
    {
        var project = MakeProject("P");
        new ProjectList(Path.Combine(DataFolder, "projects.json")).Save([UnityProject.TryOpen(project)!]);
        var import = MakeImport(() => { Thread.Sleep(200); return [(1, $"Unity.exe -projectPath \"{project}\"")]; });
        await import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/a.png", "a"))]);
        var detecting = import.DetectAsync();
        var running = import.ImportCommand.ExecuteAsync(null);
        await WaitUntil(() => import.InstallQuestion.Length > 0 || running.IsCompleted);
        Assert.Contains("追加しますか", import.InstallQuestion);
        import.AnswerInstallCommand.Execute(false);
        await Task.WhenAll(running, detecting);
    });

    [Fact]
    public Task 関連付けで開くと追加したファイルを渡す() => OnUi(async () =>
    {
        var file = MakePackage("a.unitypackage", (1, "Assets/a.png", "a"));
        var import = MakeImport();
        await import.AddPathsAsync([file]);
        await import.ImportCommand.ExecuteAsync(null);
        Assert.Equal([file], Shell.Launched);
        Assert.Equal("Unityで開きました！", import.Message);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task 元のファイルが消えていれば渡さずに理由を出す(int count) => OnUi(async () =>
    {
        var files = Enumerable.Range(1, count).Select(i => MakePackage($"{i}.unitypackage", (i, $"Assets/{i}.png", "a"))).ToArray();
        var import = MakeImport();
        await import.AddPathsAsync(files);
        File.Delete(files[0]);
        await import.ImportCommand.ExecuteAsync(null);
        Assert.Empty(Shell.Launched);
        Assert.Contains("見つかりません", import.Message);
    });

    [Fact]
    public Task 結合済みのファイルが消えていれば作り直す() => OnUi(async () =>
    {
        var import = MakeImport();
        await import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/a.png", "a")), MakePackage("b.unitypackage", (2, "Assets/b.png", "b"))]);
        await import.PrepareDragCommand.ExecuteAsync(null);
        File.Delete(import.ReadyFile!);
        await import.ImportCommand.ExecuteAsync(null);
        Assert.True(File.Exists(Assert.Single(Shell.Launched)));
    });

    [Fact]
    public Task 追加できないものが混ざっても読めた分で計画を作る() => OnUi(async () =>
    {
        var bad = Path.Combine(Root, "bad.unitypackage");
        File.WriteAllText(bad, "x");
        var import = MakeImport();
        await import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/Editor/a.cs", "a")), bad, MakePackage("b.unitypackage", (1, "Assets/Editor/a.cs", "b"))]);
        Assert.Equal(2, import.Queue.Count);
        Assert.Single(import.Conflicts);
        Assert.Equal(["a.unitypackage（スクリプト1件）", "b.unitypackage（スクリプト1件）"], import.Notices);
        Assert.Contains("bad.unitypackage", import.Message);

        import.ClearCommand.Execute(null);
        Assert.False(import.HasNotices || import.HasConflicts || import.HasQueue);
    });
}
