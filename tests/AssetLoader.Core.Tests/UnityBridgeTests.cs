using System.Runtime.CompilerServices;
using AssetLoader.Core.Unity;
using UnityEditor;
using UnityEngine;

namespace AssetLoader.Core.Tests;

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

    private static string Exchange(UnityProject p, string file) => Path.Combine(p.FolderPath, "Library", "AssetLoaderBridge", file);

    private static void FakeAlive(UnityProject p)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Exchange(p, "x"))!);
        File.WriteAllText(Exchange(p, "alive.json"), "{\"pid\":1}");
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
    public void 追加と取り外しで元の状態に戻り他のファイルは残す()
    {
        var p = MakeProject("P");
        var folder = Path.Combine(p.FolderPath, "Assets", "AssetLoaderBridge");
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
    public async Task 受け取られなければ取り消す()
    {
        var p = MakeProject("P");
        Assert.False(await _bridge.SendAsync(p, "x.unitypackage", TimeSpan.Zero)); // 未接続
        FakeAlive(p);
        Assert.False(await _bridge.SendAsync(p, "x.unitypackage", TimeSpan.FromMilliseconds(300)));
        Assert.Equal(["alive.json"], Directory.GetFiles(Path.GetDirectoryName(Exchange(p, "x"))!).Select(Path.GetFileName));
    }

    [Fact]
    public async Task 選んだプロジェクトだけが読み込む()
    {
        var a = MakeProject("A");
        var b = MakeProject("B");
        FakeAlive(b);

        // プロジェクトAをUnityで開いた状態を、実際の連携スクリプトと代用品で再現する
        UnityEngine.Application.dataPath = a.FolderPath + "/Assets";
        RuntimeHelpers.RunClassConstructor(typeof(EditorApplication).Assembly.GetType("AssetLoader.Bridge.AssetLoaderBridge")!.TypeHandle);
        void Tick() { EditorApplication.timeSinceStartup += 1; EditorApplication.update!(); }
        Assert.True(_bridge.IsConnected(a));

        var package = MakePackage("日本語 名.unitypackage", (1, "Assets/a.png", "a"));

        var toB = _bridge.SendAsync(b, package, TimeSpan.FromMilliseconds(300));
        Tick();
        Assert.False(await toB);
        Assert.Empty(AssetDatabase.Imported);

        var toA = _bridge.SendAsync(a, package, TimeSpan.FromSeconds(10));
        while (!File.Exists(Exchange(a, "request.json"))) await Task.Delay(10);
        EditorApplication.isCompiling = true;
        Tick();
        Assert.Empty(AssetDatabase.Imported);
        EditorApplication.isCompiling = false;
        Tick();
        Assert.True(await toA);
        Assert.Equal((package, true), Assert.Single(AssetDatabase.Imported));

        EditorApplication.Quit();
        Assert.False(_bridge.IsConnected(a));
    }
}
