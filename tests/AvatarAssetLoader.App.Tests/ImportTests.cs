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
}
