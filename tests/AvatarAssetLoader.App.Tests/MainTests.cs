using AvatarAssetLoader.Core;
using AvatarAssetLoader.Core.Booth;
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
    public Task リストへ追加している途中は_保存場所を変更できない() => OnUi(async () =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        var add = main.Import.AddPathsAsync([MakePackage("a.unitypackage", (1, "Assets/a.png", "a"))]);
        Assert.Equal((true, false), (main.Import.IsBusy, main.Import.HasQueue));
        main.OpenStorageCommand.Execute(null);
        Assert.Null(main.Storage);
        Assert.Contains("追加が終わってから", main.Status);
        await add;
        main.Import.ClearCommand.Execute(null);
        main.OpenStorageCommand.Execute(null);
        Assert.NotNull(main.Storage);
    });

    [Fact]
    public Task 設定を保存できなければ_切り替えを元に戻して知らせる() => OnUi(async () =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        main.OpenSettingsCommand.Execute(null);
        var settings = main.Settings!;
        foreach (var name in new[] { "booth.json.tmp", "update.json.tmp" }) Directory.CreateDirectory(Path.Combine(DataFolder, name)); // 書き込めなくする
        foreach (var (change, get) in new (Action, Func<bool>)[]
        {
            (() => settings.UseBooth = false, () => settings.UseBooth),
            (() => settings.CompressImages = false, () => settings.CompressImages),
            (() => main.Update.CheckOnStartup = false, () => main.Update.CheckOnStartup),
        })
        {
            settings.Error = "";
            change();
            await WaitUntil(get);
            Assert.Contains("設定を保存できませんでした", settings.Error);
        }

        foreach (var name in new[] { "booth.json.tmp", "update.json.tmp" }) Directory.Delete(Path.Combine(DataFolder, name));
        settings.UseBooth = false;
        Assert.Equal("", settings.Error);
        main.Update.CheckOnStartup = false;
        Assert.Equal((false, true), (BoothSettings.Load(Path.Combine(DataFolder, "booth.json")).Enabled, BoothSettings.Load(Path.Combine(DataFolder, "booth.json")).CompressImages));
        Assert.False(UpdateSettings.Load(Path.Combine(DataFolder, "update.json")).CheckOnStartup);
    });

    [Fact]
    public Task BOOTHの設定を読めずに開いても_保存したら実際の値を表示する() => OnUi(() =>
    {
        using var main = new MainViewModel(Shell, DataFolder, Log);
        var file = Path.Combine(DataFolder, "booth.json");
        new BoothSettings().Save(file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) main.OpenSettingsCommand.Execute(null);
        Assert.Contains("読み取れませんでした", main.Settings!.Error);
        main.Settings.CompressImages = true;
        Assert.Equal((true, true, ""), (main.Settings.UseBooth, main.Settings.CompressImages, main.Settings.Error));
        Assert.True(BoothSettings.Load(file).Enabled);
        return Task.CompletedTask;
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
