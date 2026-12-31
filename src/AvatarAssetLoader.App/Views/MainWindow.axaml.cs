using System.ComponentModel;
using System.Windows.Input;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.ViewModels;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.Views;

public partial class MainWindow : Window, IShell
{
    private const double SidebarWidth = 220;
    private const double MaxSidebarWidth = 480;
    private const double MinListWidth = 300; // 一覧にアセットを1列は出せる幅

    /// <summary>左の欄の幅から、いちばん上の階層の行で、名前に使える幅を求める。開閉の印と左右の余白を除く。</summary>
    public static readonly IValueConverter TopRowWidth = new FuncValueConverter<double, double>(width => Math.Max(0, width - 48));

    private RowDefinition AvatarRow => Filters.RowDefinitions[2];

    private bool _draggingOut;
    private object? _menuTarget;
    private bool _enterDown;
    private bool _exiting;
    private WindowSettings? _placement;
    private readonly CategoryDrag _categoryDrag;
    private readonly CategoryDrag _avatarDrag;
    private readonly AutoScroll _autoScroll;
    private readonly List<Fade> _dialogs; // 後ろから手前の順
    private readonly Dictionary<Fade, (Control Control, object? Data)?> _focusBefore = [];
    private (Control Control, object? Data)? _focusToRestore; // 閉じた直後に、次の画面が開くことがある
    private Control? _focusBeforeMenu;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };

    public MainWindow()
    {
        InitializeComponent();
        _categoryDrag = new CategoryDrag(CategoryTree);
        _avatarDrag = new CategoryDrag(AvatarList);
        _autoScroll = new AutoScroll(this, AssetList, ScrollMark);
        _dialogs = this.GetLogicalDescendants().OfType<Fade>().Where(f => f.IsModal).ToList();
        foreach (var dialog in _dialogs) dialog.ShownChanged += (_, _) => OnDialogChanged(dialog);
        AddHandler(KeyDownEvent, KeepFocusInDialog, RoutingStrategies.Tunnel);
        AddHandler(TappedEvent, OnBlankTapped); // 押した時点で働くと、余白から指で送ったときも選択が外れる
        CategoryTree.AddHandler(PointerPressedEvent, KeepSelectionOnRightClick, RoutingStrategies.Tunnel);
        // 行を選ぶと処理済みになるため、処理済みのものも受け取る
        foreach (var list in new Control[] { CategoryTree, AvatarList }) list.AddHandler(PointerPressedEvent, ShowAllOnDoubleClick, RoutingStrategies.Bubble, handledEventsToo: true);
        Columns.SizeChanged += (_, e) =>
        {
            var sidebar = Columns.ColumnDefinitions[0];
            sidebar.MaxWidth = Math.Clamp(e.NewSize.Width - Columns.ColumnDefinitions[2].Width.Value - MinListWidth, sidebar.MinWidth, MaxSidebarWidth);
        };
        // 高さを変えるまでは中身に合わせ、230で止める。変えた後は、その高さにする
        var defaultMaxHeight = AvatarPanel.MaxHeight;
        AvatarRow.PropertyChanged += (_, e) =>
        {
            if (e.Property == RowDefinition.HeightProperty) AvatarPanel.MaxHeight = AvatarRow.Height.IsAuto ? defaultMaxHeight : double.PositiveInfinity;
        };
        // ウィンドウが小さいときも、カテゴリの欄を残す。決めた高さは変えないので、広げると戻る
        Filters.SizeChanged += (_, e) =>
            AvatarRow.MaxHeight = Math.Max(AvatarRow.MinHeight, e.NewSize.Height - Filters.RowDefinitions[0].ActualHeight - Filters.RowDefinitions[1].MinHeight);
        _statusTimer.Tick += (_, _) => { if (DataContext is MainViewModel vm) vm.Status = ""; };
        AddHandler(KeyDownEvent, IgnoreRepeatedEnter, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Enter) _enterDown = false; }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _enterDown = false; // 別のアプリの上で離すと、離したことが届かない
        Closing += (_, e) =>
        {
            // Windowsの終了とアップデートでは、確認で止めない
            if (_exiting || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown || DataContext is not MainViewModel vm) return;
            e.Cancel = !vm.CanExit();
        };
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) =>
            e.DragEffects = !_draggingOut && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    /// <summary>前に閉じたときの位置と大きさ、対応アバターの欄の高さで開き、閉じるときに保存する。表示する前に呼ぶ。</summary>
    public void KeepPlacement(string filePath, AppLog log)
    {
        var saved = WindowSettings.Load(filePath);
        if (saved?.AvatarHeight is { } avatarHeight) AvatarRow.Height = new GridLength(avatarHeight);
        if (Screens.All is { Count: > 0 } screens)
        {
            var areas = screens.Select(Area).ToArray();
            var main = Area(Screens.Primary ?? screens[0]);
            // 記録がなくても、最初の大きさが画面に収まらなければ縮める
            _placement = saved?.Fit(areas, main) ?? WindowSettings.Shrink(Width, Height, main);
            if (_placement is not null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(_placement.X, _placement.Y);
                (Width, Height) = (_placement.Width, _placement.Height);
                if (_placement.Maximized) WindowState = WindowState.Maximized;
            }
        }

        // 最大化や最小化では、位置と大きさの通知が状態の変化より先に届く。状態が決まってから読む
        PositionChanged += (_, _) => Dispatcher.UIThread.Post(RememberPlacement);
        Resized += (_, _) => Dispatcher.UIThread.Post(RememberPlacement);
        Closing += (_, e) =>
        {
            if (e.Cancel) return;
            RememberPlacement();
            if (_placement is null) return;
            try
            {
                (_placement with { Maximized = LastState == WindowState.Maximized, AvatarHeight = AvatarRow.Height is { IsAbsolute: true } height ? height.Value : null }).Save(filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Error("Failed to save the window position.", ex);
            }
        };

        static ScreenArea Area(Screen s) => new(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height, s.Scaling);
    }

    private void RememberPlacement()
    {
        if (IsVisible && WindowState == WindowState.Normal)
            _placement = new WindowSettings { X = Position.X, Y = Position.Y, Width = ClientSize.Width, Height = ClientSize.Height };
    }

    /// <summary>最小化する前の状態。</summary>
    public WindowState LastState { get; private set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState != WindowState.Minimized) LastState = WindowState;
    }

    /// <summary>読み込み画面を開いていればインポートリストへ、それ以外は登録へ回す。</summary>
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_draggingOut || DataContext is not MainViewModel vm) return;
        var paths = LocalPaths(e.DataTransfer.TryGetFiles() ?? []);
        if (paths.Count == 0) return;

        if (vm.Import.IsOpen) await vm.Import.AddPathsAsync(paths);
        else if (vm.Editor is { IsNew: true, HasSource: false } editor)
        {
            editor.SetSource(paths[0]);
            vm.StartRegister(paths.Skip(1));
        }
        else vm.StartRegister(paths);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel vm) return;
        vm.PropertyChanged += (_, args) =>
        {
            // 画面の中で内容が切り替わると、入力先だった部品が隠れる
            if (args.PropertyName == nameof(vm.Editor) && vm.Editor is { } editor)
                editor.PropertyChanged += (_, a) =>
                {
                    if (a.PropertyName is nameof(editor.IsComparing) or nameof(editor.IsChoosing) or nameof(editor.IsAskingOverwrite)) FocusDialog();
                    else if (a.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy) FocusDialog(selectAll: false); // 処理中は入力欄が使えず、入力先がなくなる
                };
            else if (args.PropertyName == nameof(vm.Compatible) && vm.Compatible is { } compatible)
                compatible.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(compatible.IsBusy)) FocusDialog(selectAll: false); };
            else if (args.PropertyName == nameof(vm.Storage) && vm.Storage is { } storage)
                storage.PropertyChanged += (_, a) =>
                {
                    if (a.PropertyName == nameof(storage.IsAskingDelete)) FocusDialog();
                    else if (a.PropertyName == nameof(storage.IsBusy) && !storage.IsBusy) FocusDialog(selectAll: false);
                };
            else if (args.PropertyName == nameof(vm.Status))
            {
                _statusTimer.Stop();
                _statusTimer.Interval = TimeSpan.FromSeconds(vm.Status.Contains('\n') ? 20 : 6); // 複数行は、展開できなかったファイルなどの説明
                if (vm.Status.Length > 0) _statusTimer.Start();
            }
        };
        vm.Update.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.Update.IsFailed) && vm.Update.IsOpen) FocusDialog();
            else if (args.PropertyName == nameof(vm.Update.IsDownloading)) FocusDialog(selectAll: false);
        };
        vm.Import.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.Import.IsBusy) && !vm.Import.IsBusy) FocusDialog(selectAll: false);
        };
    }

    // ---- 入力先

    /// <summary>いちばん手前に出ている画面。</summary>
    private Fade? TopDialog => _dialogs.LastOrDefault(d => d.IsShown);

    private static bool CanFocus(Control control) => control is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && control.IsAttachedToVisualTree();

    // 開くときに今の入力先を覚え、閉じたら戻す。消えかけの画面のボタンは、キーでもう一度押せないようにする
    private void OnDialogChanged(Fade dialog)
    {
        if (dialog.IsShown)
        {
            _autoScroll.Stop();
            var focused = FocusManager?.GetFocusedElement() as Control;
            if (focused is MenuItem) focused = _focusBeforeMenu; // 右クリックメニューから開いた
            _focusBefore[dialog] = focused is null or Window ? _focusToRestore : (focused, focused.DataContext);
            FocusDialog();
            return;
        }
        if (dialog.IsKeyboardFocusWithin) FocusManager?.Focus(null);
        _focusBefore.Remove(dialog, out var saved);
        _focusToRestore = saved;
        // 閉じるのと同時に一覧を作り直すことがあるため、終わってから決める
        Dispatcher.UIThread.Post(() =>
        {
            _focusToRestore = null;
            if (FocusManager?.GetFocusedElement() is Control now && CanFocus(now) && now is not Window) return;
            // 一覧の部品は使い回すため、別の項目になっていないかも見る
            var before = saved is { } s && s.Control.DataContext == s.Data && CanFocus(s.Control) ? s.Control : null;
            if (TopDialog is { } top)
            {
                if (before is not null && top.IsVisualAncestorOf(before)) before.Focus();
                else FocusDialog();
            }
            else if (before is not null) before.Focus();
            else if (AssetList.SelectedIndex >= 0) AssetList.ContainerFromIndex(AssetList.SelectedIndex)?.Focus();
        }, DispatcherPriority.Input);
    }

    // 手前の画面の「initial」を付けた部品へ入力先を移す。使えるものがなければ、最初に使える部品にする
    private void FocusDialog(bool selectAll = true) => Dispatcher.UIThread.Post(() =>
    {
        if (TopDialog is not { } dialog) return;
        if (!selectAll && dialog.IsKeyboardFocusWithin) return;
        var controls = dialog.GetVisualDescendants().OfType<Control>().Where(CanFocus).ToList();
        var target = controls.FirstOrDefault(c => c.Classes.Contains("initial")) ?? controls.FirstOrDefault(c => !c.Classes.Contains("close")) ?? controls.FirstOrDefault();
        target?.Focus();
        if (selectAll) (target as TextBox)?.SelectAll();
    }, DispatcherPriority.Input);

    /// <summary>手前の画面を出している間に後ろへ入力先が残っていたら、手前へ移す。後ろのボタンや一覧は動かさない。</summary>
    private void KeepFocusInDialog(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || TopDialog is not { } dialog) return;
        if (e.Source is Visual source && (source == dialog || dialog.IsVisualAncestorOf(source))) return;
        // 入力先がないときのEnterは、手前の画面の確定に使う
        if (e.Key == Key.Enter && e.Source is Window) return;
        // 並べ替えなどのメニューは、画面とは別の場所に出る
        if (e.Source is Visual other && !this.IsVisualAncestorOf(other) && other != this) return;
        e.Handled = true;
        FocusDialog(selectAll: false); // 続けて打った文字で、入力済みの内容を消さない
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not MainViewModel vm) return;
        if (e.Key == Key.Escape) e.Handled = _categoryDrag.Cancel() || _avatarDrag.Cancel() || vm.CancelTop();
        if (e.Key != Key.Enter) return;
        // Enterに専用の動作がある欄では、それができないときも画面全体は確定しない
        e.Handled = e.Source is InputElement { KeyBindings.Count: > 0 } || vm.ConfirmTop();
    }

    /// <summary>Enterを押し続けたときに、次に開いた画面のボタンまで押さないようにする。複数行の欄の改行は続けられる。</summary>
    private void IgnoreRepeatedEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (_enterDown && e.Source is not TextBox { AcceptsReturn: true }) e.Handled = true;
        _enterDown = true;
    }

    /// <summary>何もない所をクリックしたら、入力先と、一覧の選択を外す。右の詳細と下のバーでは、見ている内容が消えないように、入力先だけを外す。</summary>
    private void OnBlankTapped(object? sender, TappedEventArgs e)
    {
        if (TopDialog is not null || _autoScroll.IsIgnoringClick || e.Source is not Visual source) return;
        if (!Columns.IsVisualAncestorOf(source) && source != Columns) return; // メニューと、メニューを閉じるだけのクリックは、別の部品に届く
        if (source.GetSelfAndVisualAncestors().Any(v => v is ListBoxItem or TreeViewItem or Button or TextBox or Thumb or ScrollBar)) return;
        FocusManager?.Focus(null);
        var position = e.GetPosition(Columns);
        if (!DetailPane.Bounds.Contains(position) && !ImportBar.Bounds.Contains(position) && DataContext is MainViewModel vm) vm.SelectedAsset = null;
    }

    /// <summary>左の欄のアセットは、右クリックでは選ばない。選ぶと、検索や絞り込みが外れて一覧が変わるため。</summary>
    private void KeepSelectionOnRightClick(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed && (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is AssetItem or PinnedAsset) e.Handled = true;
    }

    private void OnSidebarEdgeDoubleTapped(object? sender, TappedEventArgs e) => ResetOnRelease(sender, () => Columns.ColumnDefinitions[0].Width = new GridLength(SidebarWidth));

    private void OnAvatarEdgeDoubleTapped(object? sender, TappedEventArgs e) => ResetOnRelease(sender, () => AvatarRow.Height = GridLength.Auto);

    /// <summary>
    /// 境界線をダブルクリックした後、ボタンを放してから戻す。ダブルクリックは2回目に押した時点で届き、放すまでに少し動くと、ドラッグで上書きされるため。
    /// </summary>
    private static void ResetOnRelease(object? edge, Action reset)
    {
        if (edge is not Thumb thumb) return;
        thumb.DragCompleted += OnReleased;

        void OnReleased(object? sender, VectorEventArgs e)
        {
            thumb.DragCompleted -= OnReleased;
            reset();
        }
    }

    /// <summary>カテゴリか対応アバターの「すべて」をダブルクリックしたら、もう一方も「すべて」にする。</summary>
    /// <remarks>DoubleTappedは、2回のクリックが行の中の別の部品（文字と余白など）に当たると届かないため、押した回数で見分ける。</remarks>
    private void ShowAllOnDoubleClick(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c is ListBoxItem or TreeViewItem);
        if (row?.DataContext is CategoryItem { Name: MainViewModel.All } or AvatarItem { Name: MainViewModel.All }) (DataContext as MainViewModel)?.ShowAll();
    }

    /// <summary>右クリックしたカテゴリ、対応アバター、アセットのメニューを開く。カテゴリの欄の何もない所では、カテゴリを作るメニューを開く。中央の一覧の何もない所では開かない。</summary>
    private void OnManageRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_categoryDrag.IsDragging || _avatarDrag.IsDragging || DataContext is not MainViewModel vm) return;
        var item = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c is ListBoxItem or TreeViewItem);
        var target = item?.DataContext is PinnedAsset pinned ? pinned.Asset : item?.DataContext;
        if (item is null ? sender != CategoryTree : !MainViewModel.CanPin(target) && !MainViewModel.CanManage(target)) return;
        if (sender == AssetList) vm.SelectedAsset = target as AssetItem; // キーで開いたときは、まだ選ばれていないことがある
        _menuTarget = target;
        _focusBeforeMenu = FocusManager?.GetFocusedElement() as Control;
        var menu = (MenuFlyout)Resources[item is null ? "NewCategoryMenu" : target is AssetItem ? "AssetMenu" : "ManageMenu"]!;
        if (item is not null) PrepareMenu(menu, vm);
        // 行を基準にすると、ピン止めで行が作り直されたときに、フェードせずに閉じてしまう
        if (sender is Control list && e.TryGetPosition(list, out _)) menu.ShowAt(list, showAtPointer: true);
        else menu.ShowAt(item ?? CategoryTree);
        e.Handled = true;
    }

    /// <summary>メニューの項目を、右クリックしたものに合わせる。</summary>
    private void PrepareMenu(MenuFlyout menu, MainViewModel vm)
    {
        var items = menu.Items.OfType<MenuItem>().ToList();
        var isPinned = _menuTarget is CategoryItem { IsPinned: true } or AvatarItem { IsPinned: true } or AssetItem { IsPinned: true };
        items[0].IsVisible = MainViewModel.CanPin(_menuTarget);
        items[0].Header = isPinned ? "ピン止めを外す" : "ピン止め";
        ((Avalonia.Controls.Shapes.Path)items[0].Icon!).Data = (Geometry)this.FindResource(isPinned ? "Icon.keep_off" : "Icon.keep")!;
        if (_menuTarget is AssetItem asset)
        {
            items[2].IsEnabled = vm.HasFiles(asset);
            items[3].IsVisible = asset.HasBooth;
            return;
        }
        foreach (var manage in items.Skip(1)) manage.IsVisible = MainViewModel.CanManage(_menuTarget);
        items[2].IsVisible &= _menuTarget is AvatarItem;
    }

    private void OnPinClick(object? sender, RoutedEventArgs e)
    {
        if (_menuTarget is { } target) (DataContext as MainViewModel)?.TogglePin(target);
    }

    private void OnRenameClick(object? sender, RoutedEventArgs e) => OpenManage(isDelete: false);
    private void OnFindCompatibleClick(object? sender, RoutedEventArgs e)
    {
        if (_menuTarget is AvatarItem target) (DataContext as MainViewModel)?.FindCompatible(target.Name);
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e) => OpenManage(isDelete: true);

    private void OpenManage(bool isDelete)
    {
        if (_menuTarget is { } target) (DataContext as MainViewModel)?.OpenManage(target, isDelete);
    }

    private void OnAssetEditClick(object? sender, RoutedEventArgs e) => RunOnAsset(vm => vm.EditCommand);
    private void OnAssetFolderClick(object? sender, RoutedEventArgs e) => RunOnAsset(vm => vm.OpenFolderCommand);
    private void OnAssetBoothClick(object? sender, RoutedEventArgs e) => RunOnAsset(vm => vm.OpenBoothPageCommand);
    private void OnAssetDeleteClick(object? sender, RoutedEventArgs e) => RunOnAsset(vm => vm.AskDeleteCommand);

    private void RunOnAsset(Func<MainViewModel, ICommand> command)
    {
        if (_menuTarget is AssetItem asset && DataContext is MainViewModel vm) command(vm).Execute(asset);
    }

    private void OnNewCategoryClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.AddCategoryCommand.Execute(null);

    /// <summary>メニューは閉じるとすぐに消えるため、いったん止め、フェードが終わってから閉じる。</summary>
    private void OnMenuClosing(object? sender, CancelEventArgs e)
    {
        if (sender is not MenuFlyout { Items: [Control first, ..] } menu || first.FindAncestorOfType<MenuFlyoutPresenter>() is not { IsHitTestVisible: true } presenter) return;
        e.Cancel = true;
        presenter.IsHitTestVisible = false; // 消えかけの項目を、もう一度押せないようにする
        presenter.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = Fade.Time, Easing = new CubicEaseOut() }];
        presenter.Opacity = 0;
        var timer = DispatcherTimer.RunOnce(menu.Hide, Fade.Time);
        menu.Closed += Restore;

        // 途中で別の項目のメニューを開いたときも、ここを通ってから開く
        void Restore(object? _, EventArgs args)
        {
            menu.Closed -= Restore;
            timer.Dispose();
            presenter.Transitions = null;
            (presenter.Opacity, presenter.IsHitTestVisible) = (1, true);
        }
    }

    /// <summary>並べ替えのメニューで、今の並び順にチェックマークを付ける。</summary>
    private void OnSortOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu || DataContext is not MainViewModel vm) return;
        var items = menu.Items.OfType<MenuItem>().ToList();
        var current = items.FirstOrDefault(i => i.Tag as string == vm.Sort) ?? items[0];
        foreach (var item in items) item.Icon = item == current ? new PathIcon { Data = (Geometry)this.FindResource("Icon.check")! } : null;
    }

    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string sort } && DataContext is MainViewModel vm) vm.Sort = sort;
    }

    private async void OnFilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: FileItem item }) await DragFileOutAsync(e, item.File.FullPath);
    }

    /// <summary>ファイルをUnityなど他のアプリへドラッグして渡す。</summary>
    public async Task DragFileOutAsync(PointerPressedEventArgs e, string path)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (await StorageProvider.TryGetFileFromPathAsync(path) is not { } file) return;

        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        _draggingOut = true;
        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy);
        }
        finally
        {
            _draggingOut = false;
        }
    }

    public async Task<IReadOnlyList<string>> PickPackagesAsync() => LocalPaths(await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
    {
        Title = "unitypackageを選ぶ",
        AllowMultiple = true,
        FileTypeFilter = [new FilePickerFileType("unitypackage") { Patterns = ["*.unitypackage"] }],
    }));

    public async Task<string?> PickAssetFileAsync() => LocalPaths(await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
    {
        Title = "登録するファイルを選ぶ",
        FileTypeFilter = [new FilePickerFileType("圧縮ファイル・unitypackage") { Patterns = ["*.zip", "*.rar", "*.7z", "*.unitypackage"] }, FilePickerFileTypes.All],
    })).FirstOrDefault();

    public async Task<string?> PickFolderAsync(string title) =>
        LocalPaths(await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })).FirstOrDefault();

    public Task<bool> LaunchFileAsync(string path) => Launcher.LaunchFileInfoAsync(new FileInfo(path));
    public Task<bool> OpenFolderAsync(string path) => Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
    public Task<bool> OpenUrlAsync(Uri url) => Launcher.LaunchUriAsync(url);
    public void Exit()
    {
        _exiting = true;
        Close();
    }

    public void Restart()
    {
        SingleInstance.RestartOnExit = true;
        Exit();
    }

    private static List<string> LocalPaths(IEnumerable<IStorageItem> items) => items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
}
