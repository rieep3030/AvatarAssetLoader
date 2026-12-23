using AssetLoader.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace AssetLoader.Views;

public partial class MainWindow : Window, IShell
{
    private bool _draggingOut;
    private object? _menuTarget;

    public MainWindow()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) =>
            e.DragEffects = !_draggingOut && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, OnDrop);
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

    /// <summary>右クリックしたカテゴリか対応アバターのメニューを開く。</summary>
    private void OnManageRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } item || !MainViewModel.CanManage(item.DataContext)) return;
        _menuTarget = item.DataContext;
        ((MenuFlyout)Resources["ManageMenu"]!).ShowAt(item, showAtPointer: e.TryGetPosition(item, out _));
        e.Handled = true;
    }

    private void OnRenameClick(object? sender, RoutedEventArgs e) => OpenManage(isDelete: false);
    private void OnDeleteClick(object? sender, RoutedEventArgs e) => OpenManage(isDelete: true);

    private void OpenManage(bool isDelete)
    {
        if (_menuTarget is { } target) (DataContext as MainViewModel)?.OpenManage(target, isDelete);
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

    private static List<string> LocalPaths(IEnumerable<IStorageItem> items) => items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
}
