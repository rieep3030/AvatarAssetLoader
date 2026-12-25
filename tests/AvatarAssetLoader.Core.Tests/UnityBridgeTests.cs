using System.Runtime.CompilerServices;
using System.Text.Json;
using AvatarAssetLoader.Core.Unity;
using UnityEditor;
using UnityEngine;

namespace AvatarAssetLoader.Core.Tests;

public class UnityBridgeTests : TempFolder
{
    private readonly UnityBridge _bridge = new(_ => true);

    private UnityProject MakeProject(string name)
    {
        var folder = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.Combine(folder, "Assets"));
        Directory.CreateDirectory(Path.Combine(folder, "ProjectSettings"));
        File.WriteAllText(Path.Combine(folder, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.22f1\nm_EditorVersionWithRevision: x\n");
        return UnityProject.TryOpen(folder)!;
    }

    private static string Exchange(UnityProject p, string file) => Path.Combine(p.FolderPath, "Library", "AvatarAssetLoaderBridge", file);

    private static void FakeAlive(UnityProject p)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Exchange(p, "x"))!);
        File.WriteAllText(Exchange(p, "alive.json"), JsonSerializer.Serialize(new { pid = 1, version = UnityBridge.Version, project = p.FolderPath }));
    }

    [Fact]
    public void プロジェクトを判別できる()
    {
        Assert.Equal("2022.3.22f1", MakeProject("P").Version);
        Assert.Null(UnityProject.TryOpen(Root));
    }

    [Fact]
    public void プロジェクト一覧を保存して読み直せる()
    {
        var file = Path.Combine(Root, "data", "projects.json");
        var p = MakeProject("P");
        new ProjectList(file).Save([p]);
        Assert.Equal([p], new ProjectList(file).Load());
    }

    [Fact]
    public void 一時的に開けないプロジェクトも保存から消えない()
    {
        var file = Path.Combine(Root, "data", "projects.json");
        var (a, b, c) = (MakeProject("A"), MakeProject("B"), MakeProject("C"));
        new ProjectList(file).Save([a, b]);
        Directory.Move(b.FolderPath, b.FolderPath + "-外した");

        var list = new ProjectList(file);
        Assert.Equal([a], list.Load());
        list.Save([a, c]);
        Directory.Move(b.FolderPath + "-外した", b.FolderPath);
        Assert.Equal([a, c, b], new ProjectList(file).Load());

        // 途中で開けるようになったものも、外せば消える
        Directory.Move(b.FolderPath, b.FolderPath + "-外した");
        list = new ProjectList(file);
        Assert.Equal([a, c], list.Load());
        Directory.Move(b.FolderPath + "-外した", b.FolderPath);
        list.Save([a, c, b]);
        list.Save([a, c]);
        Assert.Equal([a, c], new ProjectList(file).Load());
        list.Save([a, c, b]);

        // 見えているときに外したものは消える
        list = new ProjectList(file);
        list.Load();
        list.Save([a]);
        Assert.Equal([a], new ProjectList(file).Load());
    }

    [Fact]
    public void 追加と取り外しで元の状態に戻り他のファイルは残す()
    {
        var p = MakeProject("P");
        var folder = Path.Combine(p.FolderPath, "Assets", "AvatarAssetLoaderBridge");
        _bridge.Install(p);
        Assert.Equal(BridgeState.Installed, _bridge.GetState(p));
        File.WriteAllText(folder + ".meta", "");
        _bridge.Uninstall(p);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(p.FolderPath, "Assets")));

        _bridge.Install(p);
        var mine = Path.Combine(folder, "Editor", "Mine.cs");
        File.WriteAllText(mine, "");
        _bridge.Uninstall(p);
        Assert.True(File.Exists(mine));
        Assert.Equal(BridgeState.NotInstalled, _bridge.GetState(p));
    }

    [Fact]
    public void 名前を変える前のスクリプトを入れ替える()
    {
        var p = MakeProject("P");
        var old = Path.Combine(p.FolderPath, "Assets", "AssetLoaderBridge");
        void MakeOld()
        {
            Directory.CreateDirectory(Path.Combine(old, "Editor"));
            foreach (var file in new[] { "Editor/AssetLoaderBridge.cs", "Editor/AssetLoaderBridge.cs.meta", "Editor.meta" }) File.WriteAllText(Path.Combine(old, file), "");
            File.WriteAllText(old + ".meta", "");
        }

        MakeOld();
        Assert.Equal(BridgeState.Outdated, _bridge.GetState(p));
        _bridge.Install(p);
        Assert.Equal(BridgeState.Installed, _bridge.GetState(p));
        Assert.Equal(["AvatarAssetLoaderBridge"], Directory.EnumerateFileSystemEntries(Path.Combine(p.FolderPath, "Assets")).Select(Path.GetFileName));

        MakeOld();
        _bridge.Uninstall(p);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(p.FolderPath, "Assets")));
    }

    [Fact]
    public async Task 古い版のスクリプトや取り外し後は接続とみなさない()
    {
        var p = MakeProject("P");
        FakeAlive(p);
        Assert.True(_bridge.IsConnected(p));
        _bridge.Install(p);
        Assert.False(_bridge.IsConnected(p));
        File.WriteAllText(Exchange(p, "alive.json"), "{\"pid\":1}");
        Assert.False(await _bridge.WaitForConnectionAsync(p, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(@"""C:\U\Unity.exe"" -projectPath ""C:\My Projects\ミナト"" -useHub", @"C:\My Projects\ミナト")]
    [InlineData(@"C:\U\Unity.exe -projectpath C:\P\A -x", @"C:\P\A")]
    [InlineData(@"C:\U\Unity.exe -createProject ""C:\P\新規""", @"C:\P\新規")]
    [InlineData(@"C:\U\Unity.exe", null)]
    [InlineData(@"C:\U\Unity.exe -batchMode -projectPath C:\P\A", null)]
    [InlineData(@"C:\U\Unity.exe -adb2 -batchMode -name AssetImportWorker0 -projectPath C:/P/A", null)]
    [InlineData(@"C:\U\Unity.exe -projectPath ""C:\P\my -batch test""", @"C:\P\my -batch test")]
    public void 起動引数からプロジェクトを読み取る(string commandLine, string? expected) =>
        Assert.Equal(expected, UnityDetector.ParseProjectPath(commandLine));

    [Fact]
    public void 起動中のプロジェクトだけを重複なく返す()
    {
        var p = MakeProject("My Project");
        var found = new UnityDetector(() => [(1, $"Unity.exe -projectPath \"{p.FolderPath}\""), (2, $"Unity.exe -projectPath \"{p.FolderPath}/\""), (3, $"Unity.exe -projectPath \"{Root}\"")]).Find();
        Assert.Equal([new RunningUnity(1, p)], found);
    }

    [Fact]
    public void 自動追加の設定を保存して読み直せる()
    {
        var file = Path.Combine(Root, "data", "bridge.json");
        var p = MakeProject("P");
        var s = BridgeSettings.Load(file);
        Assert.False(s.AutoInstall || s.IsExcluded(p));
        s.AutoInstall = true;
        s.SetExcluded(p, true);
        s.Save(file);
        s = BridgeSettings.Load(file);
        Assert.True(s.AutoInstall && s.IsExcluded(p));
        s.SetExcluded(p, false);
        Assert.False(s.IsExcluded(p));
    }

    [Fact]
    public void 改行の形が変わっただけなら更新は要らない()
    {
        var p = MakeProject("P");
        _bridge.Install(p);
        var script = Path.Combine(p.FolderPath, UnityBridge.ScriptRelativePath);
        var text = File.ReadAllText(script).Replace("\r\n", "\n");
        File.WriteAllText(script, text.Replace("\n", "\r\n"));
        Assert.Equal(BridgeState.Installed, _bridge.GetState(p));
        File.WriteAllText(script, text + "// 変更");
        Assert.Equal(BridgeState.Outdated, _bridge.GetState(p));
    }

    [Theory]
    [InlineData("AvatarAssetLoaderBridge", true)]
    [InlineData("AvatarAssetLoaderBridge/Editor", true)]
    [InlineData("AvatarAssetLoaderBridge/Editor/AvatarAssetLoaderBridge.cs", false)]
    [InlineData("AssetLoaderBridge/Editor", true)]
    public void 場所がリンクなら外のファイルを変えない(string link, bool isFolder)
    {
        if (OperatingSystem.IsWindows()) return; // シンボリックリンクの作成に権限がいる
        var p = MakeProject("P");
        var outside = Directory.CreateDirectory(Path.Combine(Root, "outside")).FullName;
        foreach (var name in new[] { "AvatarAssetLoaderBridge.cs", "AssetLoaderBridge.cs" }) File.WriteAllText(Path.Combine(outside, name), "大切な内容");
        var path = Path.Combine(p.FolderPath, "Assets", link);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (isFolder) Directory.CreateSymbolicLink(path, outside);
        else File.CreateSymbolicLink(path, Path.Combine(outside, "AvatarAssetLoaderBridge.cs"));

        Assert.Throws<IOException>(() => _bridge.Install(p));
        Assert.Throws<IOException>(() => _bridge.Uninstall(p));
        Assert.All(Directory.GetFiles(outside), f => Assert.Equal("大切な内容", File.ReadAllText(f)));
        Assert.Equal(2, Directory.GetFiles(outside).Length);
    }

    [Fact]
    public void リンクを通した場所で開いていても接続とみなす()
    {
        if (OperatingSystem.IsWindows()) return;
        var p = MakeProject("P");
        FakeAlive(p);
        var link = Path.Combine(Root, "Link");
        Directory.CreateSymbolicLink(link, p.FolderPath);
        Assert.True(_bridge.IsConnected(UnityProject.TryOpen(link)!));
    }

    [Fact]
    public async Task 受け取られなければ取り消す()
    {
        var p = MakeProject("P");
        Assert.Equal(SendResult.NoResponse, await _bridge.SendAsync(p, "x.unitypackage", TimeSpan.Zero)); // 未接続
        FakeAlive(p);
        Assert.Equal(SendResult.NoResponse, await _bridge.SendAsync(p, "x.unitypackage", TimeSpan.FromMilliseconds(300)));
        Assert.False(File.Exists(Exchange(p, "request.json")));
    }

    [Fact]
    public async Task 選んだプロジェクトだけが読み込む()
    {
        var a = MakeProject("A");
        var b = MakeProject("B");
        FakeAlive(b);

        // プロジェクトAをUnityで開いた状態を、実際の連携スクリプトと代用品で再現する
        UnityEngine.Application.dataPath = a.FolderPath + "/Assets";
        RuntimeHelpers.RunClassConstructor(typeof(EditorApplication).Assembly.GetType("AvatarAssetLoader.Bridge.AvatarAssetLoaderBridge")!.TypeHandle);
        void Tick() { EditorApplication.timeSinceStartup += 1; EditorApplication.update!(); }
        // 前の版の記録が使用中でも、空いたときに書き直して接続する
        Directory.CreateDirectory(Path.GetDirectoryName(Exchange(a, "x"))!);
        File.WriteAllText(Exchange(a, "alive.json"), "{\"pid\":1,\"version\":2}");
        using (new FileStream(Exchange(a, "alive.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Tick();
        Assert.False(_bridge.IsConnected(a));
        Tick();
        Assert.True(_bridge.IsConnected(a));

        var package = MakePackage("日本語 名.unitypackage", (1, "Assets/a.png", "a"));

        var toB = _bridge.SendAsync(b, package, TimeSpan.FromMilliseconds(300));
        Tick();
        Assert.Equal(SendResult.NoResponse, await toB);
        Assert.Empty(AssetDatabase.Imported);

        var toA = _bridge.SendAsync(a, package, TimeSpan.FromSeconds(10));
        while (!File.Exists(Exchange(a, "request.json"))) await Task.Delay(10);
        EditorApplication.isCompiling = true;
        Tick();
        Assert.Empty(AssetDatabase.Imported);
        EditorApplication.isCompiling = false;
        Tick();
        Assert.Equal(SendResult.Opened, await toA);
        Assert.Equal((package, true), Assert.Single(AssetDatabase.Imported));

        // ファイルがなければ、成功にしない
        var gone = _bridge.SendAsync(a, Path.Combine(Root, "gone.unitypackage"), TimeSpan.FromSeconds(10));
        while (!File.Exists(Exchange(a, "request.json"))) await Task.Delay(10);
        Tick();
        Assert.Equal(SendResult.FileNotFound, await gone);

        // アプリが途中で終わって残った古い依頼や、壊れた依頼は、実行せずに片付ける
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var request in new[] { JsonSerializer.Serialize(new { id = "x", packagePath = package, createdAt = now - 61 }), "{}", "", "壊れた内容" })
        {
            File.WriteAllText(Exchange(a, "request.json"), request);
            Tick();
            Assert.False(File.Exists(Exchange(a, "request.json")));
        }
        Assert.Single(AssetDatabase.Imported);

        // ほかのソフトが使用中で読めない間は、依頼を残す
        File.WriteAllText(Exchange(a, "request.json"), JsonSerializer.Serialize(new { id = "x", packagePath = package, createdAt = now }));
        using (new FileStream(Exchange(a, "request.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Tick();
        Assert.True(File.Exists(Exchange(a, "request.json")));
        Tick();
        Assert.Equal(2, AssetDatabase.Imported.Count);

        // 起動中に複製したプロジェクトには、接続しない
        var copy = MakeProject("Copy");
        Directory.CreateDirectory(Path.GetDirectoryName(Exchange(copy, "x"))!);
        File.WriteAllText(Exchange(copy, "alive.json"), File.ReadAllText(Exchange(a, "alive.json")));
        Assert.False(_bridge.IsConnected(copy));

        // 記録が消えても、スクリプトが動いていれば接続が戻る
        File.Delete(Exchange(a, "alive.json"));
        Assert.False(_bridge.IsConnected(a));
        Tick();
        Assert.True(await _bridge.WaitForConnectionAsync(a, TimeSpan.FromSeconds(1)));

        EditorApplication.Quit();
        Assert.False(_bridge.IsConnected(a));
    }
}
