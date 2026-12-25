using AvatarAssetLoader.Core.Library;
using AvatarAssetLoader.ViewModels;
using AvatarAssetLoader.Views;

namespace AvatarAssetLoader.AppTests;

public class MainTests : AppTest
{
    [Fact]
    public Task 空のデータでメイン画面を開ける() => OnUi(async () =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        var window = new MainWindow { DataContext = main };
        window.Show();
        await WaitUntil(() => window.IsVisible);
        Assert.True(main.IsLibraryEmpty);
        window.Close();
    });

    [Fact]
    public Task 追加できなかった理由は読み込み画面を開いても残る() => OnUi(async () =>
    {
        Directory.CreateDirectory(Path.Combine(Root, "asset"));
        File.WriteAllText(Path.Combine(Root, "asset", "壊れた.unitypackage"), "x");
        using (var library = new AssetLibrary(DataFolder))
            await library.RegisterAsync(Path.Combine(Root, "asset"), StorageMode.Copy, new AssetInfo { Title = "衣装A", Category = "衣装" });
        using var main = new MainViewModel(Shell, DataFolder, Log);
        main.SelectedAsset = main.VisibleAssets.Single();
        await WaitUntil(() => main.Files.Count == 1);
        await main.AddToImportCommand.ExecuteAsync(main.Files[0]);
        await WaitUntil(() => main.Import.IsOpen);
        Assert.Contains("壊れた.unitypackage", main.Import.Message);
        main.Import.CloseCommand.Execute(null);
        Assert.Equal("", main.Import.Message);
    });

    [Theory]
    [InlineData(StorageMode.Copy, 1)]
    [InlineData(StorageMode.Reference, 2)]
    public Task アセットを削除すると消えたファイルだけリストから外れる(StorageMode mode, int left) => OnUi(async () =>
    {
        MakePackage("asset/a.unitypackage", (1, "Assets/a.png", "a"));
        var other = MakePackage("other.unitypackage", (2, "Assets/b.png", "b"));
        using (var library = new AssetLibrary(DataFolder))
            await library.RegisterAsync(Path.Combine(Root, "asset"), mode, new AssetInfo { Title = "衣装A", Category = "衣装" });

        using var main = new MainViewModel(Shell, DataFolder, Log);
        main.SelectedAsset = main.VisibleAssets.Single();
        await WaitUntil(() => main.Files.Count == 1);
        await main.Import.AddPathsAsync([main.Files[0].File.FullPath, other]);
        Assert.Equal(2, main.Import.Queue.Count);

        main.AskDeleteCommand.Execute(null);
        main.DeleteCommand.Execute(null);
        Assert.Empty(main.VisibleAssets);
        Assert.Equal(left, main.Import.Queue.Count);
        Assert.Equal(mode == StorageMode.Copy, main.Status.Contains("インポートリストからも1件"));
    });
}
