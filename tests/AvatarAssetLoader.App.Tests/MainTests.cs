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

    [Fact]
    public Task 保存場所のフォルダが消えていても_確認して変更できる() => OnUi(async () =>
    {
        Directory.CreateDirectory(Path.Combine(Root, "asset"));
        File.WriteAllText(Path.Combine(Root, "asset", "a.txt"), "a");
        using (var library = new AssetLibrary(DataFolder))
            await library.RegisterAsync(Path.Combine(Root, "asset"), StorageMode.Copy, new AssetInfo { Title = "衣装A", Category = "衣装" });
        using var main = new MainViewModel(Shell, DataFolder, Log);
        Directory.Delete(Path.Combine(DataFolder, "assets"), true);

        main.OpenStorageCommand.Execute(null);
        Shell.Folder = Path.Combine(Root, "new");
        await main.Storage!.PickCommand.ExecuteAsync(null);
        await main.Storage.MoveCommand.ExecuteAsync(null);
        Assert.Contains("フォルダが見つかりません", main.Storage.Error);
        Assert.Equal(Path.Combine(DataFolder, "assets"), main.Storage.Current);

        await main.Storage.MoveCommand.ExecuteAsync(null);
        Assert.Null(main.Storage);
        Assert.Contains("変更しました", main.Status);
        Assert.Single(main.VisibleAssets);
        Assert.Equal(AssetFolderMover.TargetIn(Path.Combine(Root, "new")), StorageSettings.Load(Path.Combine(DataFolder, "storage.json")).AssetsFolder);
    });

    [Fact]
    public Task リセットは_決めた言葉を入力したときだけ始まる() => OnUi(async () =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        main.OpenSettingsCommand.Execute(null);
        main.Settings!.OpenResetCommand.Execute(null);
        var reset = main.Reset!;
        Assert.False(reset.DeleteFiles);
        Assert.False(reset.ResetCommand.CanExecute(null));
        reset.Confirmation = "rese";
        Assert.False(reset.ResetCommand.CanExecute(null));
        Assert.False(main.ConfirmTop()); // Enterでは始めない
        Assert.True(main.CancelTop());
        Assert.Null(main.Reset);
        Assert.NotNull(main.Settings);

        main.OpenResetCommand.Execute(null);
        Assert.Equal("", main.Reset!.Confirmation);
        main.Reset.Confirmation = " Reset ";
        await main.Reset.ResetCommand.ExecuteAsync(null);
        Assert.True(Shell.Restarted);
        Assert.True(File.Exists(Path.Combine(DataFolder, "reset.json")));
    });

    [Fact]
    public Task リセットを始められなければ_理由を出してやり直せる() => OnUi(async () =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        Directory.CreateDirectory(Path.Combine(DataFolder, "reset.json.tmp"));
        main.OpenResetCommand.Execute(null);
        main.Reset!.Confirmation = "reset";
        await main.Reset.ResetCommand.ExecuteAsync(null);
        Assert.Contains("開始できませんでした", main.Reset.Error);
        Assert.False(Shell.Restarted);
        Assert.True(main.Reset.ResetCommand.CanExecute(null));
    });
}
