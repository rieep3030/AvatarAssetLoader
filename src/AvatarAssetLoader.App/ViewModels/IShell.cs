namespace AvatarAssetLoader.ViewModels;

/// <summary>画面側だけが行える、OSのダイアログ表示や関連付けでの起動。</summary>
public interface IShell
{
    Task<IReadOnlyList<string>> PickPackagesAsync();
    Task<string?> PickAssetFileAsync();
    Task<string?> PickFolderAsync(string title);
    Task<bool> LaunchFileAsync(string path);
    Task<bool> OpenFolderAsync(string path);
    Task<bool> OpenUrlAsync(Uri url);
    void Exit();
}
