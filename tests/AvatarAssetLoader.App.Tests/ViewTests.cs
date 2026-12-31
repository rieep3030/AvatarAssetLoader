using AvatarAssetLoader.Core.Booth;
using AvatarAssetLoader.Core.Library;
using AvatarAssetLoader.ViewModels;
using AvatarAssetLoader.Views;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.AppTests;

/// <summary>実物のメイン画面を、キー操作で動かす。</summary>
public class ViewTests : AppTest
{
    private void Register(int count)
    {
        Directory.CreateDirectory(DataFolder);
        using var store = new LibraryStore(Path.Combine(DataFolder, "library.db"));
        for (var i = 1; i <= count; i++)
            store.Add(new Asset(new Guid(i, 0, 0, new byte[8]), new AssetInfo { Title = $"衣装{i:0000}", Category = "衣装", Avatars = ["ミナト"] }, StorageMode.Reference, Root, new DateTime(2026, 1, 1).AddMinutes(-i)));
    }

    private Task OnWindow(Func<MainWindow, MainViewModel, Task> test, int width = 1240, int height = 780) => OnUi(async () =>
    {
        Directory.CreateDirectory(DataFolder);
        new BoothSettings { Enabled = false }.Save(Path.Combine(DataFolder, "booth.json")); // 登録画面を開くだけで、実際に検索してしまう
        using var main = new MainViewModel(Shell, DataFolder, Log);
        var window = new MainWindow { DataContext = main, Width = width, Height = height };
        window.Show();
        await Settle(window);
        await test(window, main);
        window.Close();
    });

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(5);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        window.UpdateLayout();
    }

    private static async Task Press(Window window, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        window.KeyPressQwerty(key switch { Key.Tab => PhysicalKey.Tab, Key.Enter => PhysicalKey.Enter, Key.Escape => PhysicalKey.Escape, Key.Down => PhysicalKey.ArrowDown, Key.Right => PhysicalKey.ArrowRight, Key.End => PhysicalKey.End, _ => throw new ArgumentException() }, (RawInputModifiers)modifiers);
        window.KeyReleaseQwerty(key switch { Key.Tab => PhysicalKey.Tab, Key.Enter => PhysicalKey.Enter, Key.Escape => PhysicalKey.Escape, Key.Down => PhysicalKey.ArrowDown, Key.Right => PhysicalKey.ArrowRight, _ => PhysicalKey.End }, (RawInputModifiers)modifiers);
        await Settle(window);
    }

    private static Control? Focused(Window window) => window.FocusManager?.GetFocusedElement() as Control;
    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Theory]
    [InlineData(KeyModifiers.None)]
    [InlineData(KeyModifiers.Shift)]
    public Task 重ねて出した画面からTabで後ろへ抜けない(KeyModifiers modifiers)
    {
        Register(3);
        return OnWindow(async (window, main) =>
        {
            main.AskDeleteCommand.Execute(null);
            await Settle(window);
            var dialog = Find<Border>(window, "DeleteView");
            Assert.Equal("キャンセル", (Focused(window) as Button)?.Content);
            for (var i = 0; i < 10; i++)
            {
                await Press(window, Key.Tab, modifiers);
                Assert.True(dialog.IsVisualAncestorOf(Focused(window)!));
            }

            // 後ろに入力先が残っていても、後ろのボタンは押されない
            Find<Button>(window, "RegisterButton").Focus();
            await Press(window, Key.Enter);
            Assert.Null(main.Editor);
            Assert.True(dialog.IsVisualAncestorOf(Focused(window)!));
        });
    }

    [Fact]
    public Task 編集中に後ろの編集ボタンで入力が消えない()
    {
        Register(1);
        return OnWindow(async (window, main) =>
        {
            main.EditCommand.Execute(null);
            await Settle(window);
            var editor = main.Editor!;
            editor.Memo = "長い入力";
            for (var i = 0; i < 30; i++) await Press(window, Key.Tab);
            Assert.True(Find<EditorDialog>(window, "EditorView").IsVisualAncestorOf(Focused(window)!));
            Assert.Same(editor, main.Editor);
            Assert.Equal("長い入力", main.Editor!.Memo);
        });
    }

    [Fact]
    public Task 閉じると入力先が元の場所へ戻る()
    {
        Register(5);
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            list.ContainerFromIndex(0)!.Focus();
            await Press(window, Key.Right);
            Assert.Equal(1, list.SelectedIndex);
            main.OpenSettingsCommand.Execute(null);
            await Settle(window);
            Assert.True(Find<SettingsDialog>(window, "SettingsView").IsVisualAncestorOf(Focused(window)!));
            await Press(window, Key.Escape);
            Assert.Same(list.ContainerFromIndex(1), Focused(window));

            // 一覧を作り直したときは、選んでいるものへ移す
            main.EditCommand.Execute(null);
            await Settle(window);
            main.Editor!.Title = "変更後";
            await main.Editor.SaveCommand.ExecuteAsync(null);
            await Settle(window);
            Assert.Same(list.ContainerFromIndex(list.SelectedIndex), Focused(window));
        });
    }

    [Fact]
    public Task スクロールした後もTabで選んでいる項目へ入る()
    {
        Register(300);
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            list.SelectedIndex = 7;
            window.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "並べ替え").Focus();
            list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, 8000);
            await Settle(window);
            await Press(window, Key.Tab);
            Assert.Same(list.ContainerFromIndex(7), Focused(window));
        });
    }

    [Fact]
    public Task 処理が終わった後に打った文字で名前が消えない()
    {
        Register(1);
        return OnWindow(async (window, main) =>
        {
            main.EditCommand.Execute(null);
            await Settle(window);
            main.Editor!.IsBusy = true;
            await Settle(window);
            main.Editor.IsBusy = false;
            await Settle(window);
            Assert.True(Find<EditorDialog>(window, "EditorView").IsVisualAncestorOf(Focused(window)!));
            window.KeyTextInput("x");
            await Settle(window);
            Assert.Contains("衣装0001", main.Editor.Title);
        });
    }

    [Fact]
    public Task 続けて登録しても最初の入力先へ戻る() => OnWindow(async (window, main) =>
    {
        var paths = new[] { "a", "b" }.Select(n => Directory.CreateDirectory(Path.Combine(Root, n)).FullName).ToArray();
        new BoothSettings { Enabled = false }.Save(Path.Combine(DataFolder, "booth.json"));
        var search = window.GetVisualDescendants().OfType<TextBox>().First();
        search.Focus();
        main.StartRegister(paths);
        await Settle(window);
        main.Editor!.CancelCommand.Execute(null);
        await Settle(window);
        Assert.NotNull(main.Editor);
        main.Editor.CancelCommand.Execute(null);
        await Settle(window);
        Assert.Null(main.Editor);
        Assert.Same(search, Focused(window));
    });

    [Fact]
    public Task 右クリックメニューから開いた画面を閉じると左の欄へ戻る() => OnWindow(async (window, main) =>
    {
        var item = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => (i.DataContext as CategoryItem)?.Name == "髪型");
        item.Focus();
        item.RaiseEvent(new ContextRequestedEventArgs());
        await Settle(window);
        var menu = (MenuFlyout)window.Resources["ManageMenu"]!;
        menu.Items.OfType<MenuItem>().ElementAt(1).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        await Settle(window);
        Assert.NotNull(main.Manage);
        await Press(window, Key.Escape);
        await Task.Delay(300);
        await Settle(window);
        Assert.Same(item, Focused(window));
    });

    [Fact]
    public Task 画面の中で問いが出たら取り消す側へ入力先が移る() => OnWindow(async (window, main) =>
    {
        await main.Import.OpenCommand.ExecuteAsync(null);
        await Settle(window);
        Assert.True(Find<ImportDialog>(window, "ImportView").IsVisualAncestorOf(Focused(window)!)); // リストが空で「読み込む」を押せないとき
        main.Import.InstallQuestion = "追加しますか？";
        await Settle(window);
        Assert.Equal("キャンセル", (Focused(window) as Button)?.Content);
        main.Import.InstallQuestion = "";
        await Settle(window);
        Assert.True(Find<ImportDialog>(window, "ImportView").IsVisualAncestorOf(Focused(window)!));
    });

    [Fact]
    public Task 件数が多くても見えている分だけ部品を作る()
    {
        Register(1500);
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            int Made() => list.GetVisualDescendants().OfType<ListBoxItem>().Count();
            Assert.InRange(Made(), 8, 60);

            list.ContainerFromIndex(0)!.Focus();
            await Press(window, Key.Down);
            Assert.Equal(4, list.SelectedIndex); // 1行に4件
            await Press(window, Key.End);
            Assert.Equal(1499, list.SelectedIndex);
            Assert.Same(list.ContainerFromIndex(1499), Focused(window));
            Assert.InRange(Made(), 8, 60);

            main.SearchText = "衣装0777";
            await Settle(window);
            Assert.Equal("衣装0777", main.SelectedAsset?.Info.Title);
            Assert.Equal(1, Made());
            main.SearchText = "";
            await Settle(window);
            Assert.Equal("衣装0777", main.SelectedAsset?.Info.Title);
            Assert.InRange(Made(), 8, 60);
        });
    }

    [Fact]
    public Task 一覧の部品は重ならずに並び幅を変えると折り返す()
    {
        Register(30);
        return OnWindow(async (window, _) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            int Columns() => list.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.Bounds.X).Distinct().Count();
            var items = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.Equal(items.Count, items.Select(i => i.Bounds.Position).Distinct().Count());
            Assert.Equal(4, Columns());
            window.Width = 1600;
            await Settle(window);
            Assert.Equal(6, Columns());
        });
    }

    [Fact]
    public Task 同じ結果の絞り込みではファイルを読み直さない()
    {
        File.WriteAllText(Path.Combine(Root, "a.unitypackage"), "x");
        Register(3);
        return OnWindow(async (window, main) =>
        {
            await WaitUntil(() => main.Files.Count > 0);
            var changes = 0;
            main.Files.CollectionChanged += (_, _) => changes++;
            foreach (var text in new[] { "衣", "衣装", "衣装0", "衣装0001" }) main.SearchText = text;
            await Settle(window);
            Assert.Equal(0, changes);
            main.SearchText = "衣装0002";
            await WaitUntil(() => changes > 0 && main.Files.Count > 0);
            main.SearchText = "ない";
            Assert.Empty(main.Files);
        });
    }

    [Fact]
    public Task 読み上げの名前が付いている()
    {
        Register(2);
        return OnWindow(async (window, main) =>
        {
            static string? Name(Control c) => ControlAutomationPeer.CreatePeerForElement(c).GetName();
            Assert.Equal(["衣装0001", "衣装0002"], Find<ListBox>(window, "AssetList").GetVisualDescendants().OfType<ListBoxItem>().Select(Name));
            var names = window.GetVisualDescendants().OfType<Control>().Where(c => c is ListBoxItem or TreeViewItem).Select(Name).ToList();
            Assert.Contains("ミナト", names);
            Assert.Contains("髪型", names);

            main.EditCommand.Execute(null);
            await Settle(window);
            var inputs = window.GetVisualDescendants().OfType<Control>().Where(c => c is TextBox or ComboBox && c.IsEffectivelyVisible).ToList();
            Assert.NotEmpty(inputs);
            Assert.All(inputs, i => Assert.False(string.IsNullOrEmpty(Name(i))));
        });
    }

    [Fact]
    public Task 案内文と選択中の文字が読める濃さになっている() => OnWindow(async (window, main) =>
    {
        var placeholder = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PART_Placeholder" && t.IsEffectivelyVisible);
        Assert.Equal(1, placeholder.Opacity);
        var box = window.GetVisualDescendants().OfType<TextBox>().First();
        Assert.Equal(Colors.White, (box.SelectionForegroundBrush as ISolidColorBrush)?.Color);
        main.Theme.SelectCommand.Execute(main.Theme.Colors.Single(c => c.Key == "sakura"));
        Assert.Equal(Color.Parse("#3A1622"), (box.SelectionForegroundBrush as ISolidColorBrush)?.Color);
        main.Theme.SelectCommand.Execute(main.Theme.Colors[0]);

        main.StartRegister([Directory.CreateDirectory(Path.Combine(Root, "登録")).FullName]);
        await Settle(window);
        var hint = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "選択してください" && t.IsEffectivelyVisible);
        window.TryFindResource("Muted", window.ActualThemeVariant, out var muted);
        Assert.Equal((1, (muted as ISolidColorBrush)!.Color), (hint.Opacity, (hint.Foreground as ISolidColorBrush)!.Color));
    });

    [Fact]
    public Task 読み込み先の選択肢は名前と起動中を読み上げ_処理の後は入力先が戻る() => OnWindow(async (window, main) =>
    {
        await main.Import.OpenCommand.ExecuteAsync(null);
        await Settle(window);
        var box = window.GetVisualDescendants().OfType<ComboBox>().Single(b => ControlAutomationPeer.CreatePeerForElement(b).GetName() == "読み込み先");
        main.Import.Destinations[0].ProcessId = 1;
        box.IsDropDownOpen = true;
        await Settle(window);
        Assert.Equal(main.Import.Destinations[0].Label + "、起動中", ControlAutomationPeer.CreatePeerForElement(box.ContainerFromIndex(0)!).GetName());
        box.IsDropDownOpen = false;
        await Settle(window);

        box.Focus();
        main.Import.IsBusy = true;
        await Settle(window);
        main.Import.IsBusy = false;
        await Settle(window);
        Assert.True(window.FocusManager!.GetFocusedElement() is Control { IsEffectivelyEnabled: true } and not Window);
    });

    [Fact]
    public Task 移動先を選ぶボタンが右の欄に収まる()
    {
        Register(1);
        using (var store = new LibraryStore(Path.Combine(DataFolder, "library.db"))) store.SetReferencePath(new Guid(1, 0, 0, new byte[8]), Path.Combine(Root, "ない場所"));
        return OnWindow(async (window, main) =>
        {
            await WaitUntil(() => main.IsMissing);
            await Settle(window);
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "参照先のファイルを選ぶ");
            Assert.True(button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width - 10);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task 大きいウィンドウでも設定の内容を中央に置く(int page) => OnWindow(async (window, main) =>
    {
        main.OpenSettingsCommand.Execute(null);
        main.Settings!.SelectedPage = page;
        await Settle(window);
        var content = window.GetVisualDescendants().OfType<Grid>().Single(g => g.MaxWidth == 860 && g.IsEffectivelyVisible);
        Assert.Equal(860, content.Bounds.Width);
        Assert.Equal(220 + (1920 - 220) / 2.0, content.TranslatePoint(new Point(430, 0), window)!.Value.X, 10.0); // 左の欄は220
    }, 1920, 1080);

    [Theory]
    [InlineData(0, "ここにドロップ")]
    [InlineData(1, "キーワードを減らすか")]
    public Task 最小のウィンドウでも一覧の案内文が切れない(int count, string message)
    {
        Register(count);
        return OnWindow(async (window, main) =>
        {
            main.SearchText = count > 0 ? "一致しない" : "";
            await Settle(window);
            var text = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text?.Contains(message) == true);
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1);
            Assert.True(text.TranslatePoint(new Point(text.Bounds.Width, 0), window)!.Value.X <= 980 - 330); // 右の欄は330
        }, 980, 520);
    }

    [Fact]
    public Task ピン止めの状態に合わせてメニューのアイコンを変える()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var pin = ((MenuFlyout)window.Resources["ManageMenu"]!).Items.OfType<MenuItem>().First();
            foreach (var (header, icon) in new[] { ("ピン止め", "Icon.keep"), ("ピン止めを外す", "Icon.keep_off") })
            {
                var category = window.GetVisualDescendants().OfType<TreeViewItem>().First(t => t.DataContext is CategoryItem { Name: "小物" });
                category.RaiseEvent(new ContextRequestedEventArgs());
                await Settle(window);
                Assert.Equal(header, pin.Header);
                Assert.Same(window.FindResource(icon), ((Avalonia.Controls.Shapes.Path)pin.Icon!).Data);
                main.TogglePin(category.DataContext!);
                await Settle(window);
            }
        });
    }

    [Fact]
    public Task 最初からあるカテゴリはピン止めできないが_並べ替えはできる()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            TreeViewItem Category(string name) => Row(window, d => d is CategoryItem c && c.Name == name);
            async Task<string[]> Open(Control item)
            {
                item.RaiseEvent(new ContextRequestedEventArgs());
                await Settle(window);
                var menu = (MenuFlyout)window.Resources["ManageMenu"]!;
                string[] shown = menu.IsOpen ? [.. Menu(window, "ManageMenu").Where(i => i.IsVisible).Select(i => (string)i.Header!)] : [];
                menu.Hide();
                await WaitUntil(() => !menu.IsOpen);
                return shown;
            }

            Assert.Equal(["名前を変更", "削除"], await Open(Category("衣装")));
            Assert.Empty(await Open(Category("アバター")));
            Assert.Equal(["ピン止め", "名前を変更", "削除"], await Open(Category("小物")));
            Assert.Equal(["ピン止め", "名前を変更", "対応する衣装・髪型を探す", "削除"], await Open(window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is AvatarItem { Name: "ミナト" })));
            main.TogglePin(main.Categories.Single(c => c.Name == "衣装"));
            Assert.DoesNotContain(main.Categories, c => c.IsPinned);

            var from = Center(window, Category("髪型"));
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            await WaitUntil(() => main.Categories.Any(c => c.IsDragging));
            window.MouseMove(Center(window, Category("アバター")) - new Point(0, 10));
            window.MouseUp(Center(window, Category("アバター")) - new Point(0, 10), MouseButton.Left);
            Assert.Equal(["すべて", "髪型", "アバター", "衣装"], main.Nodes.Take(4).Select(n => n.Name));
        });
    }

    // ---- 左の欄と、何もない所の操作

    private void RegisterAvatars()
    {
        Directory.CreateDirectory(DataFolder);
        using var store = new LibraryStore(Path.Combine(DataFolder, "library.db"));
        var day = new DateTime(2026, 1, 1);
        void Add(string title, string category, string? self, int? booth, params string[] avatars) =>
            store.Add(new Asset(Guid.NewGuid(), new AssetInfo { Title = title, Category = category, AvatarName = self, BoothId = booth, Avatars = avatars }, StorageMode.Reference, Root, day = day.AddDays(1)));
        Add("ミナト本体", "アバター", "ミナト", null);
        Add("A衣装", "衣装", null, 1234567, "ミナト");
        Add("B衣装", "衣装", null, null, "ミナト");
        Add("とても長い名前の衣装なので左の欄の幅には収まりきらないもの", "衣装", null, null);
        store.AddCategory("小物");
    }

    private static TreeViewItem Row(Window window, Func<object?, bool> match) => window.GetVisualDescendants().OfType<TreeViewItem>().Single(t => match(t.DataContext));
    private static List<MenuItem> Menu(Window window, string key) => ((MenuFlyout)window.Resources[key]!).Items.OfType<MenuItem>().ToList();

    private static async Task Click(Window window, Point point, MouseButton button = MouseButton.Left)
    {
        window.MouseMove(point);
        window.MouseDown(point, button);
        window.MouseUp(point, button);
        await Settle(window);
    }

    private static Point Center(Window window, Visual control) => control.TranslatePoint(control.Bounds.WithX(0).WithY(0).Center, window)!.Value;

    [Fact]
    public Task 境界線で左の欄の幅を変え_ダブルクリックで元に戻す() => OnWindow(async (window, main) =>
    {
        var columns = Find<Grid>(window, "Columns");
        async Task Drag(double from, double to)
        {
            window.MouseMove(new Point(from, 300));
            window.MouseDown(new Point(from, 300), MouseButton.Left);
            window.MouseMove(new Point((from + to) / 2, 300));
            window.MouseMove(new Point(to, 300));
            window.MouseUp(new Point(to, 300), MouseButton.Left);
            await Settle(window);
        }
        await Drag(217, 317);
        Assert.Equal(320, columns.ColumnDefinitions[0].ActualWidth, 1);
        await Drag(317, 900);
        Assert.Equal(480, columns.ColumnDefinitions[0].ActualWidth, 1);
        await Drag(477, 10);
        Assert.Equal(160, columns.ColumnDefinitions[0].ActualWidth, 1);

        await Task.Delay(600); // 前の操作と合わせてダブルクリックにならないようにする
        await Click(window, new Point(157, 300));
        window.MouseDown(new Point(156, 300), MouseButton.Left); // 1回目と少しずれた所を押し、手ぶれで少し動いてから放す
        window.MouseMove(new Point(160, 300));
        window.MouseUp(new Point(160, 300), MouseButton.Left);
        await Settle(window);
        Assert.Equal(220, columns.ColumnDefinitions[0].ActualWidth);
        await Task.Delay(600);
        await Drag(217, 267); // 戻した後も、またドラッグできる
        Assert.Equal(270, columns.ColumnDefinitions[0].ActualWidth, 1);
    });

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, -2)] // 文字の左端をまたいで、手がぶれたとき
    [InlineData(false, 0)]
    [InlineData(false, -2)]
    public Task すべてをダブルクリックすると_カテゴリと対応アバターの両方がすべてになる(bool onCategory, int shift)
    {
        Register(3);
        return OnWindow(async (window, main) =>
        {
            main.SearchText = "衣装";
            main.SelectedNode = main.Categories.Single(c => c.Name == "衣装");
            main.SelectedAvatar = "ミナト";
            await Settle(window);
            Control row = onCategory ? Row(window, d => d is CategoryItem { Name: "すべて" })
                : window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is AvatarItem { Name: "すべて" });
            var text = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "すべて");
            var point = text.TranslatePoint(new Point(1, text.Bounds.Height / 2), window)!.Value;

            // 1回目のクリックでは、押した側だけが変わる
            await Click(window, point);
            Assert.Equal(onCategory ? "すべて" : "衣装", main.SelectedCategory!.Name);
            Assert.Equal(onCategory ? "ミナト" : "すべて", main.SelectedAvatar);

            await Click(window, point + new Point(shift, 0));
            Assert.Equal("すべて", main.SelectedCategory!.Name);
            Assert.Same(main.SelectedCategory, main.SelectedNode);
            Assert.Equal("すべて", main.SelectedAvatar);
            Assert.Equal("衣装", main.SearchText);
        });
    }

    [Fact]
    public Task 左の欄の幅を指のダブルタップで戻しても_下のカテゴリを選ばない() => OnWindow(async (window, main) =>
    {
        var sidebar = Find<Grid>(window, "Columns").ColumnDefinitions[0];
        sidebar.Width = new GridLength(160);
        await Settle(window);
        var selected = main.SelectedNode;
        var row = Center(window, Row(window, d => d is CategoryItem { Name: "衣装" }));
        await DoubleTap(window, new Point(157, row.Y));
        Assert.Equal(220, sidebar.ActualWidth);
        Assert.Same(selected, main.SelectedNode);
    });

    private static async Task DoubleTap(Window window, Point point)
    {
        for (var i = 0; i < 2; i++)
        {
            var finger = window.TouchBegin(point);
            window.TouchEnd(finger, point);
        }
        await Settle(window);
    }

    [Fact]
    public Task カテゴリは短い長押しでつかめて_動かしている間も件数が出ている()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var row = Row(window, d => d is CategoryItem { Name: "衣装" });
            var from = row.TranslatePoint(new Point(70, 16), window)!.Value;
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            await Task.Delay(250); // つかむまでの0.15秒より長く、前の版の0.4秒より短い
            var item = (CategoryItem)row.DataContext!;
            Assert.True(item.IsDragging);
            window.MouseMove(from + new Point(0, 40));
            await Settle(window);
            Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == item.Count.ToString() && t.IsEffectivelyVisible);
            window.MouseUp(from + new Point(0, 40), MouseButton.Left);
            await Settle(window);
            Assert.Equal(["すべて", "アバター", "髪型", "衣装"], main.Categories.Take(4).Select(c => c.Name));
        });
    }

    [Fact]
    public Task 一覧の端のカテゴリを長めにクリックしても_一覧も順番も動かない()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.Categories.Single(c => c.Name == "衣装").IsExpanded = true;
            await Settle(window);
            var tree = Find<TreeView>(window, "CategoryTree");
            var viewer = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(viewer.Extent.Height > viewer.Viewport.Height + 40);
            viewer.Offset = new Vector(0, 40);
            await Settle(window);
            var before = main.Categories.Select(c => c.Name).ToList();
            var edge = tree.TranslatePoint(new Point(70, 8), window)!.Value;
            window.MouseMove(edge);
            window.MouseDown(edge, MouseButton.Left);
            await Task.Delay(400);
            Assert.Contains(main.Categories, c => c.IsDragging);
            window.MouseUp(edge, MouseButton.Left);
            await Settle(window);
            Assert.Equal(40, viewer.Offset.Y);
            Assert.Equal(before, main.Categories.Select(c => c.Name));
        }, 980, 520);
    }

    [Fact]
    public Task 開閉の矢印は_長めに押しても動かさなければ開閉し_動かせば並べ替える()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var row = Row(window, d => d is CategoryItem { Name: "衣装" });
            var item = (CategoryItem)row.DataContext!;
            var arrow = Center(window, row.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            async Task Hold(params double[] moves)
            {
                window.MouseMove(arrow);
                window.MouseDown(arrow, MouseButton.Left);
                await Task.Delay(300);
                Assert.True(item.IsDragging);
                foreach (var y in moves) window.MouseMove(arrow + new Point(0, y));
                window.MouseUp(arrow + new Point(0, moves.LastOrDefault()), MouseButton.Left);
                await Settle(window);
            }
            string[] Order() => [.. main.Categories.Take(4).Select(c => c.Name)];

            await Hold();
            Assert.True(item.IsExpanded);
            await Hold(3); // 手ぶれ
            Assert.False(item.IsExpanded);
            await Hold(40, 0); // 動かしてから元の位置へ戻す
            Assert.False(item.IsExpanded);
            Assert.Equal(["すべて", "アバター", "衣装", "髪型"], Order());
            await Hold(40);
            Assert.False(item.IsExpanded);
            Assert.Equal(["すべて", "アバター", "髪型", "衣装"], Order());
        });
    }

    [Theory]
    [InlineData(MouseButton.Right)]
    [InlineData(MouseButton.Middle)]
    [InlineData(MouseButton.XButton1)]
    public Task 並べ替えでつかんだまま別のボタンを押すと_元の順番に戻す(MouseButton button)
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var row = Row(window, d => d is CategoryItem { Name: "衣装" });
            var item = (CategoryItem)row.DataContext!;
            var arrow = Center(window, row.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            var before = main.Categories.Select(c => c.Name).ToList();
            foreach (var y in new[] { 40, 0 }) // 動かしたときと、矢印を動かさずに押したとき
            {
                var at = arrow + new Point(0, y);
                window.MouseMove(arrow);
                window.MouseDown(arrow, MouseButton.Left);
                await Task.Delay(300);
                Assert.True(item.IsDragging);
                window.MouseMove(at);
                window.MouseDown(at, button, RawInputModifiers.LeftMouseButton);
                Assert.False(item.IsDragging);
                window.MouseUp(at, button, RawInputModifiers.LeftMouseButton);
                window.MouseUp(at, MouseButton.Left);
                await Settle(window);
                Assert.Equal(before, main.Categories.Select(c => c.Name));
                Assert.False(item.IsExpanded);
                Assert.False(((MenuFlyout)window.Resources["ManageMenu"]!).IsOpen);
            }
        });
    }

    [Fact]
    public Task 開閉の矢印は_行の左端から名前の手前まで押せる()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var row = Row(window, d => d is CategoryItem { Name: "衣装" });
            var item = (CategoryItem)row.DataContext!;
            var arrow = row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(p => p.Name == "ChevronPath");
            Assert.True(Math.Max(arrow.Bounds.Width, arrow.Bounds.Height) <= 12); // 見た目の大きさは変えない
            foreach (var (x, y) in new[] { (3, 4), (34, 4), (3, 28), (34, 28) })
            {
                var was = item.IsExpanded;
                await Click(window, row.TranslatePoint(new Point(x, y), window)!.Value);
                Assert.Equal(!was, item.IsExpanded);
                Assert.Equal("すべて", (main.SelectedNode as CategoryItem)?.Name);
            }
            await Click(window, row.TranslatePoint(new Point(45, 16), window)!.Value);
            Assert.False(item.IsExpanded);
            Assert.Same(item, main.SelectedNode);
        });
    }

    [Fact]
    public Task 最小のウィンドウでも_左の欄を広げて一覧が隠れない() => OnWindow(async (window, main) =>
    {
        var columns = Find<Grid>(window, "Columns");
        columns.ColumnDefinitions[0].Width = new GridLength(480);
        await Settle(window);
        Assert.True(columns.ColumnDefinitions[1].ActualWidth >= 300);
        Assert.Equal(980, columns.ColumnDefinitions.Sum(c => c.ActualWidth), 1);
    }, 980, 520);

    [Fact]
    public Task カテゴリの余白を右クリックすると新規作成のメニューが出る() => OnWindow(async (window, main) =>
    {
        var tree = Find<TreeView>(window, "CategoryTree");
        await Click(window, tree.TranslatePoint(new Point(80, tree.Bounds.Height - 10), window)!.Value, MouseButton.Right);
        var item = Assert.Single(Menu(window, "NewCategoryMenu"));
        Assert.True(((MenuFlyout)window.Resources["NewCategoryMenu"]!).IsOpen);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.NotNull(main.Manage);
    });

    [Fact]
    public Task ホイールクリックすると_離した向きへ一覧を送り続け_次のクリックで止まる()
    {
        Register(200);
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var mark = Find<Border>(window, "ScrollMark");
            var start = list.TranslatePoint(new Point(80, 200), window)!.Value;
            var selected = main.SelectedAsset;

            await Click(window, start, MouseButton.Middle);
            Assert.True(mark.IsVisible);
            Assert.Equal(start, Center(window, mark));
            await Task.Delay(100);
            Assert.Equal(0, viewer.Offset.Y); // 離すまでは動かない
            window.MouseMove(start + new Point(0, 200));
            await WaitUntil(() => viewer.Offset.Y > 100);
            window.MouseMove(start - new Point(0, 100));
            var far = viewer.Offset.Y;
            await WaitUntil(() => viewer.Offset.Y < far - 20);

            // 止めるクリックは、押した場所のものに働かない
            foreach (var (button, x) in new[] { (MouseButton.Left, 80), (MouseButton.Right, 80), (MouseButton.Middle, 80), (MouseButton.Left, -100) })
            {
                if (!mark.IsVisible) await Click(window, start, MouseButton.Middle);
                await Click(window, list.TranslatePoint(new Point(x, 330), window)!.Value, button);
                Assert.False(mark.IsVisible);
                Assert.False(((MenuFlyout)window.Resources["AssetMenu"]!).IsOpen);
                Assert.Same(selected, main.SelectedAsset);
                Assert.Equal("すべて", main.SelectedCategory!.Name);
            }
            var stopped = viewer.Offset.Y;
            await Task.Delay(60);
            Assert.Equal(stopped, viewer.Offset.Y);

            // 止めた後のクリックは、普段どおり働く
            await Click(window, start);
            Assert.NotSame(selected, main.SelectedAsset);
        });
    }

    [Fact]
    public Task ホイールを押したまま動かしたときは_放すと止まる()
    {
        Register(200);
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var mark = Find<Border>(window, "ScrollMark");
            var start = list.TranslatePoint(new Point(80, 200), window)!.Value;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Middle);
            window.MouseMove(start + new Point(0, 150), RawInputModifiers.MiddleMouseButton);
            await WaitUntil(() => viewer.Offset.Y > 20);
            window.MouseUp(start + new Point(0, 150), MouseButton.Middle);
            Assert.False(mark.IsVisible);

            await Click(window, start, MouseButton.Middle);
            Assert.True(mark.IsVisible);
            await Press(window, Key.Escape);
            Assert.False(mark.IsVisible);

            await Click(window, start, MouseButton.Middle);
            window.MouseWheel(start, new Vector(0, -1));
            Assert.False(mark.IsVisible);

            // ホイールを押したまま別のボタンを押したとき
            var selected = main.SelectedAsset;
            window.MouseDown(start, MouseButton.Middle);
            Assert.True(mark.IsVisible);
            window.MouseDown(start, MouseButton.Right, RawInputModifiers.MiddleMouseButton);
            Assert.False(mark.IsVisible);
            window.MouseUp(start, MouseButton.Right, RawInputModifiers.MiddleMouseButton);
            window.MouseUp(start, MouseButton.Middle);
            await Settle(window);
            Assert.False(((MenuFlyout)window.Resources["AssetMenu"]!).IsOpen);
            Assert.Same(selected, main.SelectedAsset);

            await Click(window, start, MouseButton.Middle);
            main.AskDeleteCommand.Execute(null); // 別の画面が重なったとき
            await Settle(window);
            Assert.False(mark.IsVisible);
        });
    }

    [Fact]
    public Task 一覧が画面に収まっていれば_ホイールクリックしても何も起きない()
    {
        Register(2);
        return OnWindow(async (window, _) =>
        {
            await Click(window, Find<ListBox>(window, "AssetList").TranslatePoint(new Point(80, 100), window)!.Value, MouseButton.Middle);
            Assert.False(Find<Border>(window, "ScrollMark").IsVisible);
        });
    }

    [Fact]
    public Task 中央のアセットを右クリックすると_選んでから左の欄と同じメニューが出る()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            var flyout = (MenuFlyout)window.Resources["AssetMenu"]!;
            Control Tile(string title) => list.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is AssetItem a && a.Info.Title == title);
            await Click(window, list.TranslatePoint(new Point(80, list.Bounds.Height - 10), window)!.Value, MouseButton.Right);
            Assert.False(flyout.IsOpen); // 何もない所

            Assert.NotEqual("A衣装", main.SelectedAsset!.Info.Title);
            await Click(window, Center(window, Tile("A衣装")), MouseButton.Right);
            Assert.True(flyout.IsOpen);
            Assert.Equal(("A衣装", "すべて"), (main.SelectedAsset!.Info.Title, main.SelectedCategory!.Name));
            Assert.Equal(["ピン止め", "編集", "フォルダを開く", "BOOTH", "削除"], Menu(window, "AssetMenu").Where(i => i.IsVisible).Select(i => (string)i.Header!));
            Menu(window, "AssetMenu")[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Settle(window);
            Assert.Equal("A衣装", Assert.Single(main.Nodes.OfType<PinnedAsset>()).Name);
            Assert.Equal("A衣装", main.SelectedAsset!.Info.Title);
            Menu(window, "AssetMenu")[4].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("A衣装", main.DeleteTarget!.Info.Title);
            main.DeleteTarget = null;
            await Settle(window);

            Tile("B衣装").RaiseEvent(new ContextRequestedEventArgs()); // キーで開いたとき
            Assert.Equal("B衣装", main.SelectedAsset!.Info.Title);
        });
    }

    [Fact]
    public Task 左の欄のアセットの右クリックは_選択を変えずに押した行に働く()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.Categories.Single(c => c.Name == "衣装").IsExpanded = true;
            await Settle(window);
            main.SearchText = "本体";
            await Click(window, Row(window, d => d is AssetItem { Info.Title: "A衣装" }).TranslatePoint(new Point(60, 10), window)!.Value, MouseButton.Right);
            Assert.Equal(("本体", "ミナト本体"), (main.SearchText, main.SelectedAsset!.Info.Title));
            var menu = Menu(window, "AssetMenu");
            Assert.True(((MenuFlyout)window.Resources["AssetMenu"]!).IsOpen);
            Assert.Equal(["ピン止め", "編集", "フォルダを開く", "BOOTH", "削除"], menu.Where(i => i.IsVisible).Select(i => (string)i.Header!));
            menu[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu[3].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu[4].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal([Root], Shell.Launched);
            Assert.Contains("1234567", Assert.Single(Shell.Opened).ToString());
            Assert.Equal("A衣装", main.DeleteTarget!.Info.Title);
            main.DeleteTarget = null;
            menu[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("A衣装", main.Editor!.Title);
            main.Editor.CancelCommand.Execute(null);

            Row(window, d => d is AssetItem { Info.Title: "B衣装" }).RaiseEvent(new ContextRequestedEventArgs());
            await Settle(window);
            Assert.False(menu[3].IsVisible); // 商品IDがない
        });
    }

    [Fact]
    public Task ピン止めしたアセットはすべての下に出て_カテゴリの中にも残る()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.TogglePin(main.Categories.Single(c => c.Name == "小物"));
            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == "B衣装"));
            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == "A衣装"));
            await Settle(window);
            Assert.Equal(["すべて", "B衣装", "A衣装", "小物", "アバター"], main.Nodes.Take(5).Select(n => n.Name));
            Assert.Equal(3, main.Categories.Single(c => c.Name == "衣装").Assets.Count);
            Assert.Equal((3, 3), main.GetMoveRange(main.Categories.Single(c => c.Name == "小物")));

            // 選ぶと一覧と詳細にも出る。一覧で別のものを選ぶと、行の選択が外れる
            await Click(window, Center(window, Row(window, d => d is PinnedAsset { Name: "B衣装" })));
            Assert.Equal(("B衣装", "すべて", 4), (main.SelectedAsset!.Info.Title, main.SelectedCategory!.Name, main.VisibleAssets.Count));
            Assert.IsType<PinnedAsset>(main.SelectedNode);
            main.SelectedAsset = main.VisibleAssets.Single(a => a.Info.Title == "A衣装");
            Assert.Same(main.SelectedCategory, main.SelectedNode);

            Row(window, d => d is PinnedAsset { Name: "B衣装" }).RaiseEvent(new ContextRequestedEventArgs());
            await Settle(window);
            Assert.Equal("ピン止めを外す", Menu(window, "AssetMenu")[0].Header);
            Menu(window, "AssetMenu")[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(["A衣装"], main.Nodes.OfType<PinnedAsset>().Select(p => p.Name));

            var moved = main.Categories.Single(c => c.Name == "その他");
            main.MoveNode(moved, 0);
            Assert.Equal(["すべて", "A衣装", "小物", "その他"], main.Nodes.Take(4).Select(n => n.Name));
        });
    }

    [Fact]
    public Task カテゴリを開いた後にピン止めしたアセットを押すと_すべての一覧に戻る()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == "B衣装"));
            await Settle(window);
            // 同じアセットがすでに選ばれていても、検索で隠れていても、同じ
            main.SelectedNode = main.Categories.Single(c => c.Name == "衣装").Assets.Single(a => a.Info.Title == "B衣装");
            Assert.Equal("衣装", main.SelectedCategory!.Name);
            await Click(window, Row(window, d => d is PinnedAsset).TranslatePoint(new Point(60, 10), window)!.Value);
            Assert.Equal(("B衣装", "すべて", 4), (main.SelectedAsset!.Info.Title, main.SelectedCategory.Name, main.VisibleAssets.Count));

            main.SelectedNode = main.Categories.Single(c => c.Name == "アバター");
            main.SearchText = "ミナト本体";
            await Click(window, Row(window, d => d is PinnedAsset).TranslatePoint(new Point(60, 10), window)!.Value);
            Assert.Equal(("B衣装", "すべて", ""), (main.SelectedAsset!.Info.Title, main.SelectedCategory.Name, main.SearchText));

            // 編集で読み直しても、行の選択と「すべて」が残る
            main.EditCommand.Execute(main.SelectedAsset);
            await main.Editor!.SaveCommand.ExecuteAsync(null);
            await Settle(window);
            Assert.Equal(("B衣装", "すべて"), ((main.SelectedNode as PinnedAsset)?.Name, main.SelectedCategory!.Name));
        });
    }

    [Fact]
    public Task ピン止めしたアセットを長押しで並べ替える()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            string[] Pinned() => [.. main.Nodes.OfType<PinnedAsset>().Select(p => p.Name)];
            Point At(string name, double y) => Row(window, d => d is ITopNode n && n.Name == name).TranslatePoint(new Point(60, y), window)!.Value;
            async Task Drag(string name, Point to, bool cancel = false)
            {
                window.MouseMove(At(name, 16));
                window.MouseDown(At(name, 16), MouseButton.Left);
                await WaitUntil(() => Row(window, d => d is ITopNode n && n.Name == name).Classes.Contains("dragging"));
                window.MouseMove(to);
                if (cancel) await Press(window, Key.Escape);
                window.MouseUp(to, MouseButton.Left);
                await Task.Delay(250); // 滑る動きが終わるまで
                await Settle(window);
            }

            foreach (var title in new[] { "A衣装", "B衣装", "ミナト本体" }) main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == title));
            main.TogglePin(main.Categories.Single(c => c.Name == "小物"));
            await Settle(window);
            await Drag("ミナト本体", At("A衣装", 2));
            Assert.Equal(["ミナト本体", "A衣装", "B衣装"], Pinned());
            Assert.Equal("ミナト本体", (main.SelectedNode as PinnedAsset)?.Name);

            await Drag("ミナト本体", At("ワールド", 16)); // ピン止めしたカテゴリより下へは動かない
            Assert.Equal(["すべて", "A衣装", "B衣装", "ミナト本体", "小物", "アバター"], main.Nodes.Take(6).Select(n => n.Name));
            await Drag("ミナト本体", At("A衣装", 2), cancel: true);
            Assert.Equal(["A衣装", "B衣装", "ミナト本体"], Pinned());

            await Drag("B衣装", At("A衣装", 2));
            main.TogglePin(main.Categories.Single(c => c.Name == "小物")); // 読み直しても、保存した順番のまま
            Assert.Equal(["B衣装", "A衣装", "ミナト本体"], Pinned());
        });
    }

    [Fact]
    public Task ピン止めした対応アバターを長押しで並べ替える()
    {
        RegisterAvatars();
        using (var store = new LibraryStore(Path.Combine(DataFolder, "library.db")))
            store.Add(new Asset(Guid.NewGuid(), new AssetInfo { Title = "C衣装", Category = "衣装", Avatars = ["アオ", "カエデ", "ユキ"] }, StorageMode.Reference, Root, DateTime.UtcNow));
        return OnWindow(async (window, main) =>
        {
            string[] Names() => [.. main.AvatarFilters.Select(a => a.Name)];
            ListBoxItem Item(string name) => window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is AvatarItem a && a.Name == name);
            Point At(string name, double y) => Item(name).TranslatePoint(new Point(60, y), window)!.Value;
            async Task Drag(string name, Point to, bool cancel = false)
            {
                window.MouseMove(At(name, 16));
                window.MouseDown(At(name, 16), MouseButton.Left);
                await WaitUntil(() => Item(name).Classes.Contains("dragging"));
                window.MouseMove(to);
                Assert.True(Item(name).Background is ISolidColorBrush { Color.A: 255 }); // 重なった行が透けない
                if (cancel) await Press(window, Key.Escape);
                window.MouseUp(to, MouseButton.Left);
                await Task.Delay(250); // 滑る動きが終わるまで
                await Settle(window);
            }

            foreach (var name in new[] { "ユキ", "ミナト", "アオ" }) main.TogglePin(main.AvatarFilters.Single(a => a.Name == name));
            await Settle(window);
            Assert.Equal(["すべて", "ユキ", "ミナト", "アオ", "カエデ"], Names()); // 新しいものは最後に入る

            await Drag("アオ", At("ユキ", 2));
            Assert.Equal(["すべて", "アオ", "ユキ", "ミナト", "カエデ"], Names());
            Assert.Equal(["アオ", "カエデ"], main.AvatarFilters.Where(a => a.StartsGroup).Select(a => a.Name));
            Assert.Equal("アオ", main.SelectedAvatar);
            Assert.True(Item("アオ").IsSelected);
            Assert.Equal(["C衣装"], main.VisibleAssets.Select(a => a.Info.Title));

            await Drag("アオ", At("カエデ", 30)); // ピン止めしていないものより下へは動かない
            Assert.Equal(["すべて", "ユキ", "ミナト", "アオ", "カエデ"], Names());
            await Drag("アオ", At("ユキ", 2), cancel: true);
            Assert.Equal(["すべて", "ユキ", "ミナト", "アオ", "カエデ"], Names());

            // ピン止めしていないものと「すべて」は、つかめない
            foreach (var name in new[] { "カエデ", "すべて" })
            {
                window.MouseMove(At(name, 16));
                window.MouseDown(At(name, 16), MouseButton.Left);
                await Task.Delay(250);
                Assert.DoesNotContain("dragging", Item(name).Classes);
                window.MouseUp(At(name, 16), MouseButton.Left);
            }

            main.TogglePin(main.AvatarFilters.Single(a => a.Name == "ミナト")); // 読み直しても、保存した順番のまま
            Assert.Equal(["すべて", "ユキ", "アオ", "カエデ", "ミナト"], Names());
        });
    }

    [Fact]
    public Task 前の版のピン止めは並べ替えるまで名前順で_新しいものは最後に入る()
    {
        RegisterAvatars();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(DataFolder, "library.db")};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE assets SET pinned = 1 WHERE title IN ('A衣装', 'B衣装')"; // v1.2.0-rc.1は、どれも1を入れていた
            command.ExecuteNonQuery();
        }
        return OnWindow((window, main) =>
        {
            string[] Pinned() => [.. main.Nodes.OfType<PinnedAsset>().Select(p => p.Name)];
            int[] Orders() => [.. main.Nodes.OfType<PinnedAsset>().Select(p => p.Asset.Asset.PinOrder)];
            Assert.Equal(["A衣装", "B衣装"], Pinned());

            var category = main.Categories.Single(c => c.Name == "その他");
            main.MoveNode(category, 0);
            main.SaveOrder(category); // カテゴリを動かしても、アセットの順番は決めない
            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == "ミナト本体"));
            Assert.Equal(["A衣装", "B衣装", "ミナト本体"], Pinned());
            Assert.Equal([1, 1, 2], Orders());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task ピン止めの印は開閉の矢印とそろい_名前はほかの行とそろう()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == "A衣装"));
            main.Categories.Single(c => c.Name == "衣装").IsExpanded = true;
            await Settle(window);
            double Name(TreeViewItem row, string text) => row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text).TranslatePoint(default, window)!.Value.X;
            double Middle(Visual v) => Center(window, v).X;
            Visual Pin(TreeViewItem row) => row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(p => p.Classes.Contains("pin"));

            var category = Row(window, d => d is CategoryItem { Name: "衣装" });
            var arrow = category.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First();
            var top = Row(window, d => d is PinnedAsset);
            Assert.Equal(Middle(arrow), Middle(Pin(top)), 1.0);
            Assert.Equal(Name(category, "衣装"), Name(top, "A衣装"), 0.6);
            var inside = Row(window, d => d is AssetItem { Info.Title: "A衣装" });
            Assert.Equal(Name(Row(window, d => d is AssetItem { Info.Title: "B衣装" }), "B衣装"), Name(inside, "A衣装"), 0.6);
        });
    }

    [Fact]
    public Task すべてとピン止めと残りの間に横線を引く()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            string[] Starts() => main.Nodes.Where(n => n.StartsGroup).Select(n => n.Name).ToArray();
            List<double> Lines() => Find<TreeView>(window, "CategoryTree").GetVisualDescendants().OfType<GroupPanel>().Single().GetVisualChildren().OfType<Border>().Where(b => b.Bounds.Height > 0).Select(b => b.Bounds.Y).ToList();
            Assert.Equal(["アバター"], Starts());
            Assert.Single(Lines());

            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title == "A衣装"));
            main.TogglePin(main.Categories.Single(c => c.Name == "小物"));
            main.TogglePin(main.AvatarFilters.Single(a => a.Name == "ミナト"));
            await Settle(window);
            Assert.Equal(["A衣装", "アバター"], Starts());
            Assert.Equal(["ミナト"], main.AvatarFilters.Where(a => a.StartsGroup).Select(a => a.Name));
            Assert.Equal(2, Lines().Count);
            // 線は、前の項目の下端と次の項目の上端の間にある
            Assert.All(Lines().Zip(Starts()), x => Assert.InRange(x.First, 1, Row(window, d => d is ITopNode n && n.Name == x.Second).Bounds.Top - 1));

            // 並べ替えても、線は境目に残る
            main.MoveNode(main.Categories.Single(c => c.Name == "その他"), 0);
            Assert.Equal(["A衣装", "その他"], Starts());
        });
    }

    [Fact]
    public Task 保存でカテゴリが切り替わったら左の欄の選択も合わせる()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            TreeViewItem Category(string name) => Row(window, d => d is CategoryItem c && c.Name == name);
            async Task Save(string category)
            {
                main.Editor!.Category = category;
                await main.Editor.SaveCommand.ExecuteAsync(null);
                Assert.Null(main.Editor); // 保存できている
                await Settle(window);
            }

            var folder = Directory.CreateDirectory(Path.Combine(Root, "src", "新しい衣装")).FullName;
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
            await Click(window, Center(window, Category("髪型")));
            main.StartRegister([folder]);
            await Save("衣装");
            Assert.Equal(("新しい衣装", "衣装"), (main.SelectedAsset!.Info.Title, main.SelectedCategory!.Name));
            Assert.Same(main.SelectedCategory, main.SelectedNode);
            Assert.True(Category("衣装").IsSelected);

            // 元のカテゴリを押すと戻れる
            await Click(window, Center(window, Category("髪型")));
            Assert.Equal("髪型", main.SelectedCategory.Name);
            Assert.Empty(main.VisibleAssets);

            // 編集でカテゴリを変えたとき
            await Click(window, Center(window, Category("衣装")));
            main.EditCommand.Execute(main.VisibleAssets.Single(a => a.Info.Title == "A衣装"));
            await Save("髪型");
            Assert.Equal(("A衣装", "髪型"), (main.SelectedAsset!.Info.Title, main.SelectedCategory.Name));
            Assert.Same(main.SelectedCategory, main.SelectedNode);
            Assert.True(Category("髪型").IsSelected);

            // 「すべて」を選び、検索で隠れるとき
            await Click(window, Center(window, Category("すべて")));
            main.SearchText = "B衣装";
            main.EditCommand.Execute(main.VisibleAssets.Single());
            main.Editor!.Title = "C衣装";
            await Save("衣装");
            Assert.Equal(("C衣装", "衣装", ""), (main.SelectedAsset!.Info.Title, main.SelectedCategory.Name, main.SearchText));
            Assert.True(Category("衣装").IsSelected);
        });
    }

    [Theory]
    [InlineData(0, false)] // 一覧の先頭のアセットは、読み直しても選ばれたまま残る
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public Task 左の欄でアセットを選んでいても_保存で切り替わったカテゴリを選ぶ(int index, bool isPinned)
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.SelectedCategory = main.Categories.Single(c => c.Name == "衣装");
            var title = main.VisibleAssets[index].Info.Title;
            if (isPinned) main.TogglePin(main.VisibleAssets[index]);
            main.Categories.Single(c => c.Name == "衣装").IsExpanded = true;
            await Settle(window);
            await Click(window, Row(window, d => isPinned ? d is PinnedAsset p && p.Name == title : d is AssetItem a && a.Info.Title == title).TranslatePoint(new Point(60, 10), window)!.Value);
            Assert.Equal(title, (main.SelectedNode as AssetItem ?? (main.SelectedNode as PinnedAsset)?.Asset)?.Info.Title);

            var folder = Directory.CreateDirectory(Path.Combine(Root, "src", "新しい髪型")).FullName;
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
            main.StartRegister([folder]);
            main.Editor!.Category = "髪型";
            await main.Editor.SaveCommand.ExecuteAsync(null);
            await Settle(window);
            var category = isPinned ? "すべて" : "髪型"; // ピン止めした行からは「すべて」の一覧なので、隠れず、カテゴリは切り替わらない
            Assert.Equal(("新しい髪型", category), (main.SelectedAsset!.Info.Title, main.SelectedCategory!.Name));
            Assert.Equal(category, (main.SelectedNode as CategoryItem)?.Name);
            Assert.True(Row(window, d => d is CategoryItem c && c.Name == category).IsSelected);
        });
    }

    [Fact]
    public Task 同じカテゴリの中で検索に隠れるものを保存したら_左の欄でもそのアセットを選ぶ()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.SelectedNode = main.Categories.Single(c => c.Name == "衣装").Assets.Single(a => a.Info.Title == "A衣装");
            main.SearchText = "A衣装";
            var folder = Directory.CreateDirectory(Path.Combine(Root, "src", "新規")).FullName;
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
            main.StartRegister([folder]);
            main.Editor!.Category = "衣装";
            await main.Editor.SaveCommand.ExecuteAsync(null);
            await Settle(window);
            Assert.Equal("新規", main.SelectedAsset!.Info.Title);
            Assert.Same(main.SelectedAsset, main.SelectedNode);
        });
    }

    [Fact]
    public Task 一覧を読み直しても対応アバターの選択が見えたままになる()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.SelectedAvatar = "ミナト";
            main.TogglePin(main.Categories.Single(c => c.Name == "小物"));
            await Settle(window);
            Assert.Equal("ミナト", main.SelectedAvatar);
            Assert.Contains(window.GetVisualDescendants().OfType<ListBoxItem>(), i => i.IsSelected && i.DataContext is AvatarItem { Name: "ミナト" });
        });
    }

    [Fact]
    public Task 何もない所を押すと入力先と選択が外れる()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var list = Find<ListBox>(window, "AssetList");
            var blank = list.TranslatePoint(new Point(list.Bounds.Width - 120, list.Bounds.Height - 90), window)!.Value;
            var search = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);

            // 右の詳細では、見ている内容を残す
            search.Focus();
            await Click(window, new Point(1200, 700));
            Assert.False(search.IsFocused);
            Assert.NotNull(main.SelectedAsset);

            search.Focus();
            await Click(window, blank);
            Assert.False(search.IsFocused);
            Assert.Null(main.SelectedAsset);
            Assert.Empty(main.Files);

            main.TogglePin(main.Categories.Single(c => c.Name == "小物")); // 読み直しても、勝手に選ばない
            Assert.Null(main.SelectedAsset);
            main.Sort = "title-asc";
            Assert.Null(main.SelectedAsset);
            main.SearchText = "A衣装";
            Assert.Equal("A衣装", main.SelectedAsset!.Info.Title);

            // 左の欄でアセットを選んでいても外れる
            main.SearchText = "";
            main.SelectedNode = main.Categories.Single(c => c.Name == "衣装").Assets[0];
            var tree = Find<TreeView>(window, "CategoryTree");
            await Settle(window);
            await Click(window, tree.TranslatePoint(new Point(80, tree.Bounds.Height - 5), window)!.Value);
            Assert.Null(main.SelectedAsset);
            Assert.Same(main.SelectedCategory, main.SelectedNode);
        });
    }

    [Fact]
    public Task メニューを閉じるだけのクリックでは選択が外れない()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            var flyout = (MenuFlyout)window.GetVisualDescendants().OfType<Button>().First(b => b.Flyout is MenuFlyout).Flyout!;
            flyout.ShowAt(window.GetVisualDescendants().OfType<Button>().First(b => b.Flyout == flyout));
            await Settle(window);
            Assert.True(flyout.IsOpen);
            var list = Find<ListBox>(window, "AssetList");
            await Click(window, list.TranslatePoint(new Point(100, list.Bounds.Height - 90), window)!.Value);
            Assert.NotNull(main.SelectedAsset);
        });
    }

    [Theory]
    [InlineData("added-desc")]
    [InlineData("title-asc")]
    public Task 対応アバターで絞り込むと本体が先頭に来る(string sort)
    {
        RegisterAvatars();
        return OnWindow((window, main) =>
        {
            main.Sort = sort;
            main.SelectedAvatar = "ミナト";
            Assert.Equal("ミナト本体", main.VisibleAssets[0].Info.Title);
            Assert.Equal(3, main.VisibleAssets.Count);
            main.SelectedCategory = main.Categories.Single(c => c.Name == "衣装"); // 条件に合わなければ出さない
            Assert.DoesNotContain(main.VisibleAssets, a => a.Info.Title == "ミナト本体");
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task 長い名前のアセットをピン止めしても件数が隠れない()
    {
        RegisterAvatars();
        return OnWindow(async (window, main) =>
        {
            main.TogglePin(main.VisibleAssets.Single(a => a.Info.Title.StartsWith("とても長い")));
            await Settle(window);
            var tree = Find<TreeView>(window, "CategoryTree");
            var viewer = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(viewer.Extent.Width <= viewer.Viewport.Width);
        });
    }

    [Theory]
    [InlineData(FontWeight.Normal)]
    [InlineData(FontWeight.SemiBold)]
    public Task 同梱したフォントで表示する(FontWeight weight) => OnWindow((window, main) =>
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(window.FontFamily, weight: weight), out var font));
        Assert.Equal("Noto Sans JP", font.FamilyName);
        Assert.Equal(weight == FontWeight.Normal ? FontWeight.Normal : FontWeight.Bold, font.Weight);
        return Task.CompletedTask;
    });

    [Fact]
    public Task メニューと説明の吹き出しも同じフォントにする() => OnWindow(async (window, main) =>
    {
        var menu = (MenuFlyout)window.Resources["ManageMenu"]!;
        menu.ShowAt(Find<TreeView>(window, "CategoryTree"));
        await Settle(window);
        Assert.Equal(window.FontFamily, menu.Items.OfType<MenuItem>().First().FontFamily);
        menu.Hide();

        var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Flyout is MenuFlyout);
        button.Flyout!.ShowAt(button);
        await Settle(window);
        Assert.Equal(window.FontFamily, ((MenuFlyout)button.Flyout).Items.OfType<MenuItem>().First().FontFamily);
        button.Flyout.Hide();

        Assert.True(window.TryFindResource("ContentControlThemeFontFamily", out var tip)); // 説明の吹き出しが使う指定
        Assert.Equal(window.FontFamily, tip);
    });

    // ---- 対応アバターの欄の高さ

    private void RegisterAvatars(int count)
    {
        Directory.CreateDirectory(DataFolder);
        using var store = new LibraryStore(Path.Combine(DataFolder, "library.db"));
        for (var i = 1; i <= count; i++)
            store.Add(new Asset(new Guid(i, 0, 0, new byte[8]), new AssetInfo { Title = $"見本{i}", Category = "衣装", Avatars = [$"アバター{i:00}"] }, StorageMode.Reference, Root, new DateTime(2026, 1, 1)));
    }

    private static async Task DragAvatarEdge(MainWindow window, double by)
    {
        var from = Center(window, Find<GridSplitter>(window, "AvatarEdge"));
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(0, by / 2));
        window.MouseMove(from + new Point(0, by));
        window.MouseUp(from + new Point(0, by), MouseButton.Left);
        await Settle(window);
    }

    // 2回目は、手ぶれで少し動いてから放す
    private static async Task DoubleClickAvatarEdge(MainWindow window)
    {
        await Task.Delay(600); // 前の操作と合わせてダブルクリックにならないようにする
        var edge = Center(window, Find<GridSplitter>(window, "AvatarEdge"));
        await Click(window, edge - new Point(0, 2)); // 1回目は、線の上の少しずれた所を押す
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(edge + new Point(0, 3));
        window.MouseUp(edge + new Point(0, 3), MouseButton.Left);
        await Settle(window);
        await Task.Delay(600);
    }

    private static double AvatarHeight(Window window) => Find<DockPanel>(window, "AvatarPanel").Bounds.Height;

    [Fact]
    public Task 境界線のドラッグで対応アバターの欄の高さを変えダブルクリックで戻す()
    {
        RegisterAvatars(20);
        return OnWindow(async (window, _) =>
        {
            Assert.Equal(230, AvatarHeight(window));
            await DragAvatarEdge(window, -100);
            Assert.Equal(330, AvatarHeight(window), 1.0);
            await DragAvatarEdge(window, 150);
            Assert.Equal(180, AvatarHeight(window), 1.0);

            // どちらの欄も、なくなるまでは縮まない
            await DragAvatarEdge(window, -1000);
            Assert.Equal(80, Find<TreeView>(window, "CategoryTree").Bounds.Height, 1.0);
            await DragAvatarEdge(window, 1000);
            Assert.Equal(72, AvatarHeight(window), 1.0);

            await DoubleClickAvatarEdge(window);
            Assert.Equal(230, AvatarHeight(window));
            await DragAvatarEdge(window, -50); // 戻した後も、またドラッグできる
            Assert.Equal(280, AvatarHeight(window), 1.0);
        });
    }

    [Fact]
    public Task 対応アバターの欄の高さを指のダブルタップで戻しても_下の項目を選ばない()
    {
        RegisterAvatars(20);
        return OnWindow(async (window, main) =>
        {
            await DragAvatarEdge(window, 100); // 戻すと、境界線のあった所に対応アバターの行が来る
            var edge = Center(window, Find<GridSplitter>(window, "AvatarEdge"));
            var (node, avatar) = (main.SelectedNode, main.SelectedAvatar);
            for (var i = 0; i < 2; i++)
            {
                var finger = window.TouchBegin(edge);
                window.TouchEnd(finger, edge);
            }
            await Settle(window);
            Assert.Equal(230, AvatarHeight(window));
            Assert.Same(node, main.SelectedNode);
            Assert.Equal(avatar, main.SelectedAvatar);
        });
    }

    [Fact]
    public Task 小さいウィンドウではカテゴリの欄を残し広げると決めた高さに戻る()
    {
        RegisterAvatars(20);
        return OnWindow(async (window, _) =>
        {
            await DragAvatarEdge(window, -270);
            Assert.Equal(500, AvatarHeight(window), 1.0);
            window.Height = 520;
            await Settle(window);
            Assert.Equal(80, Find<TreeView>(window, "CategoryTree").Bounds.Height, 1.0);
            window.Height = 780;
            await Settle(window);
            Assert.Equal(500, AvatarHeight(window), 1.0);
        });
    }

    [Fact]
    public Task 対応アバターの欄の高さは次の起動でも使い戻せば最初の高さで開く()
    {
        RegisterAvatars(20);
        var path = Path.Combine(DataFolder, "window.json");
        return OnUi(async () =>
        {
            new BoothSettings { Enabled = false }.Save(Path.Combine(DataFolder, "booth.json"));
            Assert.Equal(330, await Open(230, window => DragAvatarEdge(window, -100)), 1.0);
            Assert.Equal(230, await Open(330, DoubleClickAvatarEdge), 1.0);
            await Open(230, _ => Task.CompletedTask);
        });

        async Task<double> Open(double expected, Func<MainWindow, Task> action)
        {
            using var main = new MainViewModel(Shell, DataFolder, Log);
            var window = new MainWindow { DataContext = main };
            window.KeepPlacement(path, Log);
            window.Show();
            await Settle(window);
            Assert.Equal(expected, AvatarHeight(window), 1.0);
            await action(window);
            var height = AvatarHeight(window);
            window.Close();
            return height;
        }
    }
}
