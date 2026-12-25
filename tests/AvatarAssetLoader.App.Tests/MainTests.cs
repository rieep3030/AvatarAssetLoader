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
}
