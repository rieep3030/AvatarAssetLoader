namespace AvatarAssetLoader.ViewModels;

public static class FileSize
{
    /// <summary>容量を、大きさに合った単位で表す。</summary>
    public static string Format(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{bytes / 1024d:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024d:0.0} MB",
        _ => $"{bytes / 1024d / 1024d / 1024d:0.0} GB",
    };
}
