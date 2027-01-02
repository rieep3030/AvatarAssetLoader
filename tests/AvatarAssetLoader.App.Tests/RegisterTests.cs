using System.Net;
using System.Text;
using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using AvatarAssetLoader.ViewModels;
using AvatarAssetLoader.Views;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.AppTests;

/// <summary>登録・編集・削除と、途中で閉じるとき。BOOTHとは通信しない。</summary>
public class RegisterTests : AppTest
{
    private MainViewModel? _main;
    private MainViewModel Main => _main ??= Open();

    private MainViewModel Open()
    {
        Directory.CreateDirectory(DataFolder);
        new BoothSettings { Enabled = false }.Save(Path.Combine(DataFolder, "booth.json"));
        return new MainViewModel(Shell, DataFolder, Log);
    }

    public override void Dispose()
    {
        _main?.Dispose();
        base.Dispose();
    }

    private string Folder(string name, string content = "a")
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, "src", name)).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), content);
        return folder;
    }

    private async Task Save(string category = "衣装")
    {
        var editor = Main.Editor!;
        editor.Category = category;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("", editor.Error);
    }

    private void Sql(string text)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(DataFolder, "library.db")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = text;
        command.ExecuteNonQuery();
    }

    [Fact]
    public Task 続けて登録しても展開できなかったことを知らせる() => OnUi(async () =>
    {
        var broken = Folder("壊れた");
        File.WriteAllText(Path.Combine(broken, "b.zip"), "zipではない");
        Main.StartRegister([broken, Folder("次")]);
        Assert.Equal((1, true), (Main.Editor!.PendingCount, Main.Editor.HasPending));
        await Save();
        Assert.Equal("次", Main.Editor!.Title);
        Assert.False(Main.Editor.HasPending);
        Assert.Contains("b.zip", Main.Status);
    });

    private async Task Register(string title, string content, bool copy = true)
    {
        var folder = Folder(title);
        MakePackage($"src/{title}/coat.unitypackage", (1, "Assets/a.cs", content));
        Main.StartRegister([folder]);
        Main.Editor!.BoothId = "90000011";
        if (Main.Editor.CanMerge) Main.Editor.IsMerge = !(Main.Editor.IsSeparate = true);
        (Main.Editor.IsCopy, Main.Editor.IsReference) = (copy, !copy);
        await Save();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task 同じ商品のアセットに統合する(bool overwrite) => OnUi(async () =>
    {
        await Register("コート", "1");
        await WaitUntil(() => Main.Files.Count == 1);
        Main.AddToImportCommand.Execute(Main.Files[0]);

        var folder = Folder("コートv2");
        MakePackage("src/コートv2/coat.unitypackage", (1, "Assets/a.cs", "22"));
        Main.StartRegister([folder]);
        var editor = Main.Editor!;
        Assert.False(editor.IsMerging);
        editor.BoothId = "90000011";
        Assert.Equal((true, "統合する", "「コート」に統合する", ""), (editor.IsMerging, editor.SaveLabel, editor.MergeLabel, editor.Notice));
        editor.NewAvatar = "ハル";
        var save = editor.SaveCommand.ExecuteAsync(null);
        await WaitUntil(() => editor.IsAskingOverwrite);
        Assert.Equal(["coat.unitypackage"], editor.OverwriteFiles);
        editor.AnswerOverwriteCommand.Execute(overwrite);
        await save;

        Assert.Null(Main.Editor);
        var asset = Assert.Single(Main.VisibleAssets);
        Assert.Equal(("コート", "ハル"), (asset.Info.Title, Assert.Single(asset.Info.Avatars)));
        Assert.Contains(overwrite ? "上書きしました" : "追加しませんでした", Main.Status);
        Assert.Equal(overwrite ? 0 : 1, Main.Import.Queue.Count); // 上書きで削除されたファイルはインポートリストからも外れる
        await WaitUntil(() => Main.Files.Count == 1 && Main.Files[0].File.RelativePath == (overwrite ? Path.Combine("コートv2", "coat.unitypackage") : "coat.unitypackage"));
    });

    [Fact]
    public Task 上書きの確認画面でキャンセルすると入力画面に戻る() => OnUi(async () =>
    {
        await Register("コート", "1");
        MakePackage("src/v2/coat.unitypackage", (1, "Assets/a.cs", "22"));
        Main.StartRegister([Path.Combine(Root, "src", "v2")]);
        var editor = Main.Editor!;
        editor.BoothId = "90000011";
        var save = editor.SaveCommand.ExecuteAsync(null);
        await WaitUntil(() => editor.IsAskingOverwrite);
        Main.CancelTop();
        await save;
        Assert.Equal((false, false, "キャンセルしました。"), (editor.IsAskingOverwrite, editor.IsBusy, editor.Error));
        Assert.Same(editor, Main.Editor);
    });

    [Fact]
    public Task 元の場所を参照するアセットには統合できない() => OnUi(async () =>
    {
        await Register("コート", "1", copy: false);
        Main.StartRegister([Folder("v2")]);
        Main.Editor!.BoothId = "90000011";
        Assert.False(Main.Editor.CanMerge);
        Assert.Contains("統合できません", Main.Editor.Notice);
        await Save();
        Assert.Equal(2, Main.VisibleAssets.Count);
    });

    [Fact]
    public Task 残りの登録をまとめてやめられる() => OnUi(() =>
    {
        Main.StartRegister([Folder("1")]);
        Main.StartRegister([Folder("2"), Folder("3"), Folder("2")]);
        Assert.Contains("あと2件", Main.Status);
        Main.Editor!.ClearPendingCommand.Execute(null);
        Main.Editor.CancelCommand.Execute(null);
        Assert.Null(Main.Editor);
        return Task.CompletedTask;
    });

    [Fact]
    public Task 削除の確認中に受け取ったら確認を閉じる() => OnUi(async () =>
    {
        Main.StartRegister([Folder("A")]);
        await Save();
        Main.AskDeleteCommand.Execute(null);
        Main.StartRegister([Folder("B")]);
        Assert.Null(Main.DeleteTarget);
        Assert.Equal("B", Main.Editor!.Title);
    });

    [Fact]
    public Task フォルダを選んでいる間に受け取ったものも登録できる() => OnUi(async () =>
    {
        var picking = new PickingShell();
        Directory.CreateDirectory(DataFolder);
        new BoothSettings { Enabled = false }.Save(Path.Combine(DataFolder, "booth.json"));
        using var main = new MainViewModel(picking, DataFolder, Log);
        main.OpenRegisterCommand.Execute(null);
        var pick = main.Editor!.PickFolderCommand.ExecuteAsync(null);
        main.Receive([Folder("右クリック")]);
        picking.Picked.SetResult(Folder("選んだもの"));
        await pick;
        Assert.Equal(("右クリック", 1), (main.Editor.Title, main.Editor.PendingCount));
        main.Editor.CancelCommand.Execute(null);
        Assert.Equal("選んだもの", main.Editor!.Title);
    });

    [Fact]
    public Task 絞り込みで隠れるアセットを登録したら条件を外して選ぶ() => OnUi(async () =>
    {
        Main.StartRegister([Folder("けむり")]);
        await Save();
        Main.SelectedCategory = Main.Categories.Single(c => c.Name == "衣装");
        Main.StartRegister([Folder("ボブ")]);
        await Save("髪型");
        Assert.Equal("ボブ", Main.SelectedAsset!.Info.Title);
        Assert.Contains("登録しました", Main.Status);
    });

    [Fact]
    public Task 一覧の読み直しに失敗しても絞り込みは使える() => OnUi(async () =>
    {
        foreach (var name in new[] { "りんご", "みかん" })
        {
            Main.StartRegister([Folder(name)]);
            await Save();
        }
        Sql("ALTER TABLE asset_tags RENAME TO moved");
        Main.TogglePin(Main.VisibleAssets[0]);
        Assert.Contains("asset_tags", Main.Status);
        Main.SearchText = "りんご";
        Assert.Equal("りんご", Assert.Single(Main.VisibleAssets).Info.Title);

        // 登録画面を開けないときは、待っているものをやめて知らせる
        Main.StartRegister([Folder("1"), Folder("2")]);
        Assert.Null(Main.Editor);
        Assert.Contains("2件の登録をキャンセルしました", Main.Status);
        Sql("ALTER TABLE moved RENAME TO asset_tags");
        Main.StartRegister([Folder("3")]);
        Assert.Equal(("3", 0), (Main.Editor!.Title, Main.Editor.PendingCount));
    });

    [Fact]
    public Task 開いているカテゴリは改名しても閉じない() => OnUi(() =>
    {
        var category = Main.Categories.Single(c => c.Name == "衣装");
        category.IsExpanded = true;
        Main.OpenManage(category, isDelete: false);
        Main.Manage!.NewName = "服";
        Main.Manage.RenameCommand.Execute(null);
        Assert.True(Main.Categories.Single(c => c.Name == "服").IsExpanded);
        return Task.CompletedTask;
    });

    [Fact]
    public Task 途中で閉じようとしたら確認し_続けるなら中止してから閉じる() => OnUi(async () =>
    {
        var window = new MainWindow { DataContext = Main };
        window.Show();
        var folder = Folder("大きい");
        for (var i = 0; i < 300; i++) File.WriteAllBytes(Path.Combine(folder, $"{i}.bin"), new byte[1 << 20]);
        Main.StartRegister([folder]);
        Main.Editor!.Category = "衣装";
        var save = Main.Editor.SaveCommand.ExecuteAsync(null);
        window.Close();
        Assert.True(window.IsVisible);
        Assert.Contains("保存中", Main.ExitQuestion);
        Assert.True(Main.CancelTop());
        Assert.Equal("", Main.ExitQuestion);
        Assert.True(Main.Editor.IsBusy);

        Shell.OnExit = window.Exit;
        window.Close();
        await Main.ExitCommand.ExecuteAsync(null);
        await save;
        Assert.False(window.IsVisible);
        // コピー先を作る前に中止できたときは、フォルダ自体がない
        var copied = new DirectoryInfo(Path.Combine(DataFolder, "assets"));
        Assert.Empty(copied.Exists ? copied.GetDirectories() : []);
    });

    [Fact]
    public Task 何もしていなければ確認せずに閉じる() => OnUi(() =>
    {
        var window = new MainWindow { DataContext = Main };
        window.Show();
        window.Close();
        Assert.False(window.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task 終了の確認は処理が進んだら今の状態に合わせる() => OnUi(async () =>
    {
        Main.StartRegister([Folder("A")]);
        await Save();
        Main.OpenStorageCommand.Execute(null);
        var storage = Main.Storage!;
        storage.Target = Path.Combine(Root, "drive", "assets");
        var move = storage.MoveCommand.ExecuteAsync(null);
        Assert.False(Main.CanExit());
        Assert.Contains("移動しています", Main.ExitQuestion);
        await move;
        Assert.Contains("元のファイルは残ります", Main.ExitQuestion);
        var delete = storage.DeleteOldCommand.ExecuteAsync(null);
        Assert.Contains("一部が残る", Main.ExitQuestion);
        await delete;
        Assert.Equal("", Main.ExitQuestion);
    });

    [Fact]
    public Task 編集中に登録待ちがあれば両方を知らせる() => OnUi(async () =>
    {
        Main.StartRegister([Folder("A")]);
        await Save();
        Main.EditCommand.Execute(null);
        Main.StartRegister([Folder("B")]);
        Assert.False(Main.CanExit());
        Assert.Contains("編集中の内容は保存されず、待機中の1件の登録もキャンセルされます", Main.ExitQuestion);
    });

    // ---- BOOTHの取り直しと検索

    private EditorViewModel Edit(AssetLibrary library, BoothClient booth, Asset? asset, Action<string>? closed = null) =>
        new(library, booth, Path.Combine(DataFolder, "booth.json"), Shell, Log, asset, (_, message) => closed?.Invoke(message));

    private static string Item(string name) => $$"""{"id":1234567,"name":"{{name}}","shop":{"name":"店"},"category":{"name":"3D衣装"},"tags":[],"images":[]}""";

    [Fact]
    public Task 取り直しを反映しなければ保存済みの商品情報は変わらない() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var name = "旧名";
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(_ => Task.FromResult(Json(Item(name)))));
        await booth.GetItemAsync(1234567);
        var (asset, _) = await library.RegisterAsync(Folder("A"), StorageMode.Reference, new AssetInfo { Title = "旧名", Shop = "店", Category = "衣装", BoothId = 1234567 });
        name = "新名";
        var editor = Edit(library, booth, asset);
        editor.RefreshCommand.Execute(null);
        await WaitUntil(() => editor.IsComparing);
        editor.DiscardChangesCommand.Execute(null);
        editor.Memo = "メモ";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("旧名", booth.FindItem(1234567)!.Name);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task 再取得は終わってから3秒間押せない(bool isFailed) => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var count = 0;
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(_ =>
        {
            count++;
            return Task.FromResult(isFailed ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json(Item("名前")));
        }));
        var (asset, _) = await library.RegisterAsync(Folder("A"), StorageMode.Reference, new AssetInfo { Title = "名前", Shop = "店", Category = "衣装", BoothId = 1234567 });
        var editor = Edit(library, booth, asset);
        Assert.True(editor.RefreshCommand.CanExecute(null));
        editor.RefreshCommand.Execute(null);
        await WaitUntil(() => editor.IsCoolingDown && !editor.IsFetching);
        var start = Environment.TickCount64;
        Assert.False(editor.RefreshCommand.CanExecute(null));
        await WaitUntil(() => editor.RefreshCommand.CanExecute(null));
        Assert.InRange(Environment.TickCount64 - start, 2500, 6000);
        Assert.Equal(1, count);
    });

    [Fact]
    public Task 編集の保存を途中でやめても登録は保存済みと伝える() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var (name, hold) = ("旧名", new TaskCompletionSource());
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(async request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)) await hold.Task;
            return Json(Item(name));
        }));
        await booth.GetItemAsync(1234567);
        var (asset, _) = await library.RegisterAsync(Folder("A"), StorageMode.Reference, new AssetInfo { Title = "旧名", Shop = "店", Category = "衣装", BoothId = 1234567 });
        name = "新名";
        var closed = "";
        var editor = Edit(library, booth, asset, message => closed = message);
        editor.RefreshCommand.Execute(null);
        await WaitUntil(() => editor.IsComparing);
        editor.Changes[0].IsChecked = true;
        editor.ApplyChangesCommand.Execute(null);

        var search = booth.SearchAsync("ほかの検索", CancellationToken.None); // 通信の順番を待たせる
        await Task.Delay(100);
        var save = editor.SaveCommand.ExecuteAsync(null);
        await WaitUntil(() => editor.IsBusy);
        editor.CancelCommand.Execute(null);
        await save;
        Assert.Equal("新名", library.Store.GetAssets().Single().Info.Title);
        Assert.StartsWith("保存しましたが", closed);
        hold.SetResult();
        await Record.ExceptionAsync(() => search);
    });

    [Fact]
    public Task 検索中に登録できなくてもブラウザで探せる() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(async _ => { await Task.Delay(Timeout.Infinite); return null!; }));
        var editor = Edit(library, booth, null);
        editor.SetSource(Directory.CreateDirectory(Path.Combine(Root, "src", "空のコート")).FullName);
        await WaitUntil(() => editor.BoothMessage.Contains("探しています"));
        editor.Category = "衣装";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.NotEqual("", editor.Error);
        Assert.Equal(("", true), (editor.BoothMessage, editor.CanSearchInBrowser));
    });

    [Fact]
    public Task 候補の画像を取得中に登録できなければ続きを取得する() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var images = 0;
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(async request =>
        {
            if (request.RequestUri!.Host == "booth.pm") return Json("""
                <ul class="search-items"><li class="item-card l-card " data-product-id="1"><a class="js-thumbnail-image" data-original="https://booth.pximg.net/1.jpg"></a>
                <a class="item-card__title-anchor--multiline nav" href="x">コート</a></li></ul>
                """);
            if (++images == 1) await Task.Delay(Timeout.Infinite);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
        }), TimeSpan.Zero);
        var editor = Edit(library, booth, null);
        editor.SetSource(Directory.CreateDirectory(Path.Combine(Root, "src", "空のコート")).FullName);
        await WaitUntil(() => images == 1);
        editor.Category = "衣装";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.NotEqual("", editor.Error);
        await WaitUntil(() => images == 2);
        Assert.False(editor.CanSearchInBrowser);
    });

    // ---- アバターに対応するアセット

    private static string Page(int id, string name, string description = "", string category = "3D衣装") =>
        $$"""{"id":{{id}},"name":"{{name}}","description":"{{description}}","shop":{"name":"店"},"category":{"name":"{{category}}"},"tags":[],"images":[]}""";

    private async Task<Asset> Add(AssetLibrary library, string title, int? boothId = null, string category = "衣装", string? avatar = null) =>
        (await library.RegisterAsync(Folder(title), StorageMode.Reference, new AssetInfo { Title = title, Category = category, BoothId = boothId, AvatarName = avatar, Avatars = avatar is null ? ["ほか"] : [] })).Asset;

    private static string[] Compatible(AssetLibrary library, string avatar) => library.Store.GetAssets().Where(a => a.Info.Avatars.Contains(avatar)).Select(a => a.Info.Title).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public Task アバターに対応する衣装と髪型を_保存済みの情報で探してから残りだけBOOTHで確かめる() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var requests = new List<string>();
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(request =>
        {
            var id = Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath);
            requests.Add(id);
            return Task.FromResult(id switch
            {
                "1" => Json(Page(1, "保存済み Manuka")),
                "2" => Json(Page(2, "説明にだけある", "対応アバター: マヌカ、しなの")),
                "3" => Json(Page(3, "対応なし", "しなの専用")),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }), TimeSpan.Zero);
        await booth.GetItemAsync(1);
        await Add(library, "本体", category: "アバター", avatar: "マヌカ");
        await Add(library, "A", 1);
        await Add(library, "B マヌカ用", category: "髪型");
        await Add(library, "C", 2);
        await Add(library, "D", 2); // 同じ商品は1回だけ確認する
        await Add(library, "E", 3);
        await Add(library, "F", 4);
        await Add(library, "ワールド", 5, "ワールド");
        await Add(library, "IDなし");
        requests.Clear();

        var message = "";
        var finder = new CompatibleViewModel(library, booth, true, Log, "マヌカ", m => message = m);
        Assert.True(finder.FindSaved());
        Assert.Equal(["A", "B マヌカ用"], Compatible(library, "マヌカ"));
        Assert.Empty(requests); // 利用者が確認を開始するまで通信しない
        Assert.Equal((2, 3), (finder.Found, finder.Total));
        await finder.StartCommand.ExecuteAsync(null);
        Assert.Equal(["2", "3", "4"], requests.Order());
        Assert.Equal(["A", "B マヌカ用", "C", "D"], Compatible(library, "マヌカ"));
        Assert.All(library.Store.GetAssets().Where(a => a.Info.Category != "アバター"), a => Assert.Contains("ほか", a.Info.Avatars)); // 元の対応アバターは残る
        Assert.Contains("4件の「対応アバター」に「マヌカ」を追加", message);
        Assert.Contains("1件は、BOOTHの商品ページが見つからなかった", message);
        Assert.Null(booth.FindItem(2)); // 保存した内容は変えない

        // 別のアバターの対応状況を調べるときは、取得済みの商品情報を再利用する
        requests.Clear();
        var next = new CompatibleViewModel(library, booth, true, Log, "しなの", _ => { });
        Assert.True(next.FindSaved());
        Assert.Equal(["C", "D", "E"], Compatible(library, "しなの"));
        Assert.Equal(1, next.Total); // 商品ページのないFだけ
        Assert.Empty(requests);
    });

    [Fact]
    public Task アバターとして登録したものには_BOOTHのカテゴリが衣装でも対応アバターを付けない() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(_ => Task.FromResult(Json(Page(1, "マヌカ対応")))), TimeSpan.Zero);
        Assert.Equal("衣装", BoothCategory.ToLibrary((await booth.GetItemAsync(1)).Category));
        await Add(library, "しなの", 1, "アバター", "しなの");
        await Add(library, "素材", 1, "ワールド"); // ほかのカテゴリは、BOOTHのカテゴリで探す
        var finder = new CompatibleViewModel(library, booth, false, Log, "マヌカ", _ => { });
        Assert.False(finder.FindSaved());
        Assert.Equal(["素材"], Compatible(library, "マヌカ"));
    });

    [Fact]
    public Task 非対応と書かれた衣装には_対応アバターを付けない() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(request =>
            Task.FromResult(Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath) switch
            {
                "1" => Json(Page(1, "コート", "マヌカ非対応")),
                "2" => Json(Page(2, "ドレス", "マヌカ対応")),
                _ => Json(Page(3, "マヌカ非対応の帽子")),
            })), TimeSpan.Zero);
        await booth.GetItemAsync(1);
        await booth.GetItemAsync(3);
        await Add(library, "A マヌカ用", 1); // 名前は対応でも、商品説明は非対応
        await Add(library, "B マヌカ非対応", 2);
        await Add(library, "C", 2);
        await Add(library, "D マヌカ用", 3);
        var finder = new CompatibleViewModel(library, booth, true, Log, "マヌカ", _ => { });
        Assert.True(finder.FindSaved());
        Assert.Empty(Compatible(library, "マヌカ"));
        await finder.StartCommand.ExecuteAsync(null);
        Assert.Equal(["C"], Compatible(library, "マヌカ"));
    });

    [Fact]
    public Task 対応アセットの確認を中止しても_見つかった分は残る() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var count = 0;
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(async request =>
        {
            if (++count == 1) return Json(Page(1, "コート", "マヌカ対応"));
            await Task.Delay(Timeout.Infinite);
            return null!;
        }), TimeSpan.Zero);
        for (var i = 1; i <= 4; i++) await Add(library, $"{i}", i);
        var message = "";
        var finder = new CompatibleViewModel(library, booth, true, Log, "マヌカ", m => message = m);
        Assert.True(finder.FindSaved());
        var run = finder.StartCommand.ExecuteAsync(null);
        await WaitUntil(() => count == 2);
        finder.CancelCommand.Execute(null);
        await run;
        Assert.Single(Compatible(library, "マヌカ"));
        Assert.Contains("残りの3件は確認していません", message);
        Assert.Contains("中止しました", message);
    });

    [Fact]
    public Task 対応アセットの確認がエラーで止まったら_続きから再実行できる() => OnUi(async () =>
    {
        using var library = new AssetLibrary(DataFolder);
        var (isFailing, requests) = (true, new List<string>());
        using var booth = new BoothClient(Path.Combine(DataFolder, "booth"), new Handler(request =>
        {
            requests.Add(Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath));
            return Task.FromResult(isFailing && requests.Count > 1 ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Json(Page(1, "コート", "マヌカ対応")));
        }), TimeSpan.Zero);
        for (var i = 1; i <= 3; i++) await Add(library, $"{i}", i);
        var message = "";
        var finder = new CompatibleViewModel(library, booth, true, Log, "マヌカ", m => message = m);
        Assert.True(finder.FindSaved());
        await finder.StartCommand.ExecuteAsync(null);
        Assert.Equal(2, requests.Count); // 自動でやり直さない
        Assert.Contains("一時的に制限", finder.Error);
        Assert.Equal((true, false, 1, ""), (finder.IsStopped, finder.IsBusy, finder.Checked, message)); // 閉じずに待つ
        Assert.Single(Compatible(library, "マヌカ"));

        isFailing = false;
        await finder.StartCommand.ExecuteAsync(null);
        Assert.Equal(4, requests.Count); // 確認済みの商品情報は再取得しない
        Assert.Equal(requests[1], requests[2]);
        Assert.Equal(3, Compatible(library, "マヌカ").Length);
        Assert.StartsWith("衣装・髪型3件の「対応アバター」に", message);
    });

    [Fact]
    public Task アバターを登録すると対応する衣装を探し_チェックを外せば探さない() => OnUi(async () =>
    {
        foreach (var title in new[] { "コート マヌカ用", "コート しなの用" })
        {
            Main.StartRegister([Folder(title)]);
            await Save();
        }
        foreach (var (name, search) in new[] { ("マヌカ", true), ("しなの", false) })
        {
            Main.StartRegister([Folder(name), Folder(name + "の次")]);
            Assert.True(Main.Editor!.SearchCompatible);
            Main.Editor.SearchCompatible = search;
            Main.Editor.AvatarName = name;
            await Save("アバター");
            Assert.Equal(name + "の次", Main.Editor!.Title); // 検索が終わると次の登録画面が開く
            Assert.StartsWith("登録しました", Main.Status);
            Assert.Equal(search, Main.Status.Contains("衣装・髪型1件の「対応アバター」に"));
            Main.Editor.CancelCommand.Execute(null);
        }
        Assert.Equal(["マヌカ"], Main.VisibleAssets.Single(a => a.Info.Title == "コート マヌカ用").Info.Avatars);
        Assert.Empty(Main.VisibleAssets.Single(a => a.Info.Title == "コート しなの用").Info.Avatars);
        Main.FindCompatible("しなの"); // 後から探す
        Assert.Equal(["しなの"], Main.VisibleAssets.Single(a => a.Info.Title == "コート しなの用").Info.Avatars);
        Assert.Null(Main.Compatible);
    });

    [Fact]
    public Task 対応する衣装を探せないときは_理由を知らせる() => OnUi(async () =>
    {
        var settings = Path.Combine(DataFolder, "booth.json");
        Main.StartRegister([Folder("本体")]);
        Main.Editor!.AvatarName = "マヌカ";
        Sql("INSERT INTO avatars (id, name) VALUES ('00000000-0000-0000-0000-000000000001', 'マヌカ')");
        using (new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None)) // ほかのアプリが使用中
        {
            Main.FindCompatible("マヌカ");
            Assert.Contains("booth.json", Main.Status);
            await Save("アバター");
            Assert.StartsWith("登録しました", Main.Status);
            Assert.Contains("booth.json", Main.Status);
        }

        Sql("ALTER TABLE avatars RENAME TO hidden");
        Main.FindCompatible("マヌカ");
        Assert.Contains("avatars", Main.Status);
        Assert.Null(Main.Compatible);
    });

    [Fact]
    public Task 対応する衣装を探す途中で失敗しても_追加した分を一覧に反映する() => OnUi(async () =>
    {
        Main.StartRegister([Folder("A マヌカ用"), Folder("B マヌカ用")]);
        await Save();
        await Save();
        Sql("INSERT INTO avatars (id, name) VALUES ('00000000-0000-0000-0000-000000000001', 'マヌカ')");
        Sql("CREATE TRIGGER stop BEFORE UPDATE ON assets WHEN old.title = 'A マヌカ用' BEGIN SELECT RAISE(ABORT, '書き込めない'); END");
        Main.FindCompatible("マヌカ");
        Assert.Contains("書き込めない", Main.Status);
        Assert.Contains("衣装・髪型1件の「対応アバター」に", Main.Status);
        using var library = new AssetLibrary(DataFolder);
        var saved = library.Store.GetAssets().ToDictionary(a => a.Info.Title, a => a.Info.Avatars.Count);
        Assert.Equal(1, saved.Values.Sum());
        Assert.All(Main.VisibleAssets, a => Assert.Equal(saved[a.Info.Title], a.Info.Avatars.Count));
    });

    [Fact]
    public Task 一覧を読み直せなかった後に編集しても_保存済みの内容は消えない() => OnUi(async () =>
    {
        Main.StartRegister([Folder("A マヌカ用")]);
        await Save();
        Sql("INSERT INTO avatars (id, name) VALUES ('00000000-0000-0000-0000-000000000001', 'マヌカ')");
        Main.EditCommand.Execute(null);
        Main.Editor!.Memo = "メモ";
        Sql("ALTER TABLE categories RENAME COLUMN pinned TO hidden"); // 保存はできるが、一覧は読み直せない
        await Main.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("pinned", Main.Status);
        Main.FindCompatible("マヌカ");
        Assert.Contains("1件の「対応アバター」に", Main.Status);
        Assert.Contains("pinned", Main.Status);
        Sql("ALTER TABLE categories RENAME COLUMN hidden TO pinned");

        Main.EditCommand.Execute(null);
        Assert.Equal("メモ", Main.Editor!.Memo);
        Main.Editor.Title = "B";
        await Save();
        var info = Assert.Single(Main.VisibleAssets).Info;
        Assert.Equal(("B", "メモ", "マヌカ"), (info.Title, info.Memo, Assert.Single(info.Avatars)));
    });

    [Fact]
    public Task 一覧を読み直せず古いままでも_もうないものは操作できない() => OnUi(async () =>
    {
        Main.StartRegister([Folder("本体")]);
        Main.Editor!.AvatarName = "マヌカ";
        await Save("アバター");
        var (asset, avatar) = (Main.VisibleAssets.Single(), Main.AvatarFilters.Single(a => a.Name == "マヌカ"));
        Sql("ALTER TABLE categories RENAME COLUMN pinned TO hidden"); // 変更はできるが、一覧は読み直せない
        Main.OpenManage(avatar, false);
        Assert.Null(Main.Manage); // カテゴリも読むため開けない
        Sql("ALTER TABLE categories RENAME COLUMN hidden TO pinned");
        Main.OpenManage(avatar, false);
        Main.Manage!.NewName = "Manuka";
        Sql("ALTER TABLE categories RENAME COLUMN pinned TO hidden");
        Main.Manage.RenameCommand.Execute(null);
        Assert.Contains("変更しました", Main.Status); // 成功したことも知らせる
        Assert.Contains("pinned", Main.Status);
        Main.DeleteTarget = asset;
        Main.DeleteCommand.Execute(null);
        Assert.Contains("「本体」を削除しました", Main.Status);
        Sql("ALTER TABLE categories RENAME COLUMN hidden TO pinned");

        foreach (var action in new Action[] { () => Main.OpenManage(avatar, true), () => Main.FindCompatible("マヌカ"), () => Main.EditCommand.Execute(asset) })
        {
            Main.Status = "";
            action();
            Assert.Contains("見つかりません", Main.Status);
        }
        Assert.Equal((null, null, null), (Main.Manage, Main.Compatible, Main.Editor));
        using var library = new AssetLibrary(DataFolder);
        Assert.Equal("Manuka", Assert.Single(library.Store.GetAvatars()).Name);
    });

    [Fact]
    public Task データを読めないときも_画面を開いたまま理由を出す() => OnUi(async () =>
    {
        Main.AddCategoryCommand.Execute(null);
        Main.OpenStorageCommand.Execute(null);
        var (manage, storage) = (Main.Manage!, Main.Storage!);
        manage.NewName = "新しい";
        storage.Target = Path.Combine(Root, "drive", "assets");

        Sql("ALTER TABLE categories RENAME TO hidden_categories");
        manage.RenameCommand.Execute(null);
        Assert.Contains("categories", manage.Error);

        Sql("ALTER TABLE assets RENAME TO hidden_assets");
        await storage.MoveCommand.ExecuteAsync(null);
        Assert.Contains("assets", storage.Error);
        Assert.False(storage.IsBusy);
    });

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request).WaitAsync(ct);
    }

    /// <summary>フォルダの選択を、途中で止めておける。</summary>
    private sealed class PickingShell : IShell
    {
        public TaskCompletionSource<string?> Picked { get; } = new();
        public Task<string?> PickFolderAsync(string title) => Picked.Task;
        public Task<IReadOnlyList<string>> PickPackagesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickAssetFileAsync() => Picked.Task;
        public Task<bool> LaunchFileAsync(string path) => Task.FromResult(true);
        public Task<bool> OpenFolderAsync(string path) => Task.FromResult(true);
        public Task<bool> OpenUrlAsync(Uri url) => Task.FromResult(true);
        public void Exit() { }
        public void Restart() { }
    }
}
