using AvatarAssetLoader.Core.Unity;
using AvatarAssetLoader.ViewModels;

namespace AvatarAssetLoader.AppTests;

public class ImportTests : AppTest
{
    private ImportViewModel MakeImport() => new(Shell, DataFolder, Log, new UnityBridge(_ => true), new UnityDetector(() => []), TimeSpan.FromMilliseconds(300));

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
