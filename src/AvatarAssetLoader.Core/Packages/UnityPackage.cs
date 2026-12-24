namespace AvatarAssetLoader.Core.Packages;

/// <summary>unitypackage内の1アセット。フォルダの場合は実体を持たない。</summary>
/// <param name="ContentHash">実体と.metaの両方から求めたハッシュ。</param>
public sealed record PackageAsset(string Guid, string Path, bool IsFolder, string ContentHash);

/// <summary>読み取り済みのunitypackage。</summary>
public sealed record UnityPackage(string FilePath, long Length, DateTime LastWriteTimeUtc, IReadOnlyList<PackageAsset> Assets)
{
    public string Name => System.IO.Path.GetFileName(FilePath);
}

/// <summary>unitypackageを読めない、または結合できない場合の例外。メッセージはそのまま画面に出す。</summary>
public sealed class PackageException(string message, Exception? inner = null) : Exception(message, inner);
