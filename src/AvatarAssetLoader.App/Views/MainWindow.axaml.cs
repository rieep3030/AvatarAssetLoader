using System.ComponentModel;
using AvatarAssetLoader.Core;
using AvatarAssetLoader.ViewModels;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.Views;

public partial class MainWindow : Window, IShell
{
    private bool _draggingOut;
    private object? _menuTarget;
    private bool _enterDown;
    private bool _exiting;
    private WindowSettings? _placement;
    private readonly CategoryDrag _categoryDrag;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };

    public MainWindow()
    {
        InitializeComponent();
        _categoryDrag = new CategoryDrag(CategoryTree);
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

    /// <summary>前に閉じたときの位置と大きさで開き、閉じるときに保存する。表示する前に呼ぶ。</summary>
    public void KeepPlacement(string filePath, AppLog log)
    {
        if (WindowSettings.Load(filePath) is { } saved && Screens.All is { Count: > 0 } screens)
        {
            _placement = saved.Fit([.. screens.Select(Area)], Area(Screens.Primary ?? screens[0]));
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(_placement.X, _placement.Y);
            (Width, Height) = (_placement.Width, _placement.Height);
            if (_placement.Maximized) WindowState = WindowState.Maximized;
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
                (_placement with { Maximized = LastState == WindowState.Maximized }).Save(filePath);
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
            if (args.PropertyName == nameof(vm.Editor) && vm.Editor is not null) FocusDialog(EditorView);
            else if (args.PropertyName == nameof(vm.Manage) && vm.Manage is not null) FocusDialog(ManageView);
            else if (args.PropertyName == nameof(vm.Storage) && vm.Storage is not null) FocusDialog(StorageView);
            else if (args.PropertyName == nameof(vm.Settings) && vm.Settings is not null) FocusDialog(SettingsView);
            else if (args.PropertyName == nameof(vm.Status))
            {
                _statusTimer.Stop();
                _statusTimer.Interval = TimeSpan.FromSeconds(vm.Status.Contains('\n') ? 20 : 6); // 複数行は、展開できなかったファイルなどの説明
                if (vm.Status.Length > 0) _statusTimer.Start();
            }
            else if (args.PropertyName == nameof(vm.DeleteTarget) && vm.DeleteTarget is not null) FocusDialog(DeleteView);
            else if (args.PropertyName == nameof(vm.ExitQuestion) && vm.ExitQuestion.Length > 0) FocusDialog(ExitView);
        };
        vm.Import.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.Import.IsOpen) && vm.Import.IsOpen) FocusDialog(ImportView);
        };
        vm.Update.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(vm.Update.IsOpen) or nameof(vm.Update.IsFailed) && vm.Update.IsOpen) FocusDialog(UpdateView);
        };
    }

    // 開いた画面の「initial」を付けた部品へ入力先を移す。後ろの一覧がキー操作で動くのも防ぐ
    private static void FocusDialog(Control dialog) => Dispatcher.UIThread.Post(() =>
    {
        var target = dialog.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Classes.Contains("initial") && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
        target?.Focus();
        (target as TextBox)?.SelectAll();
    }, DispatcherPriority.Input);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not MainViewModel vm) return;
        if (e.Key == Key.Escape) e.Handled = _categoryDrag.Cancel() || vm.CancelTop();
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

    /// <summary>右クリックしたカテゴリか対応アバターのメニューを開く。</summary>
    private void OnManageRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c is ListBoxItem or TreeViewItem) is not { } item || !MainViewModel.CanPin(item.DataContext) || _categoryDrag.IsDragging) return;
        _menuTarget = item.DataContext;
        var menu = (MenuFlyout)Resources["ManageMenu"]!;
        var items = menu.Items.OfType<MenuItem>().ToList();
        items[0].Header = _menuTarget is CategoryItem { IsPinned: true } or AvatarItem { IsPinned: true } ? "ピン止めを外す" : "ピン止め";
        foreach (var manage in items.Skip(1)) manage.IsVisible = MainViewModel.CanManage(_menuTarget);
        // 行を基準にすると、ピン止めで行が作り直されたときに、フェードせずに閉じてしまう
        if (sender is Control list && e.TryGetPosition(list, out _)) menu.ShowAt(list, showAtPointer: true);
        else menu.ShowAt(item);
        e.Handled = true;
    }

    private void OnPinClick(object? sender, RoutedEventArgs e)
    {
        if (_menuTarget is { } target) (DataContext as MainViewModel)?.TogglePin(target);
    }

    private void OnRenameClick(object? sender, RoutedEventArgs e) => OpenManage(isDelete: false);
    private void OnDeleteClick(object? sender, RoutedEventArgs e) => OpenManage(isDelete: true);

    private void OpenManage(bool isDelete)
    {
        if (_menuTarget is { } target) (DataContext as MainViewModel)?.OpenManage(target, isDelete);
    }

    /// <summary>並べ替えのメニューで、今の並び順にチェックマークを付ける。</summary>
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

    private static List<string> LocalPaths(IEnumerable<IStorageItem> items) => items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
}
