using AssetLoader.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace AssetLoader.Views;

public partial class MainWindow : Window, IShell
{
    public MainWindow()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) =>
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var paths = LocalPaths(e.DataTransfer.TryGetFiles() ?? []);
        if (paths.Count == 0) return;
        vm.Import.OpenCommand.Execute(null);
        await vm.Import.AddPathsAsync(paths);
    }

    public async Task<IReadOnlyList<string>> PickPackagesAsync() => LocalPaths(await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
    {
        Title = "unitypackageを選ぶ",
        AllowMultiple = true,
        FileTypeFilter = [new FilePickerFileType("unitypackage") { Patterns = ["*.unitypackage"] }],
    }));

    public async Task<string?> PickFolderAsync() =>
        LocalPaths(await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Unityプロジェクトのフォルダを選ぶ" })).FirstOrDefault();

    public Task<bool> LaunchFileAsync(string path) => Launcher.LaunchFileInfoAsync(new FileInfo(path));

    private static List<string> LocalPaths(IEnumerable<IStorageItem> items) => items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
}
