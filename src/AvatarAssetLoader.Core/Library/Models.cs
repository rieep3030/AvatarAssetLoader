namespace AvatarAssetLoader.Core.Library;

public enum StorageMode
{
    /// <summary>管理フォルダに実体を持つ。</summary>
    Copy,
    /// <summary>元の場所だけを記録する。</summary>
    Reference,
}

/// <summary>アバター。未購入のものは名前だけを持ち、AssetIdはnullになる。</summary>
public sealed record Avatar(Guid Id, string Name, Guid? AssetId, bool IsPinned = false);

/// <param name="Color">画像がないアセットに付ける色の番号。並べ替えても変わらない。</param>
public sealed record Category(string Name, int Color, bool IsPinned);

/// <summary>利用者が編集できる項目。</summary>
public sealed record AssetInfo
{
    public required string Title { get; init; }
    public string Shop { get; init; } = "";
    public required string Category { get; init; }
    public int? BoothId { get; init; }
    public string Memo { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>対応アバターの名前。未登録の名前は保存時に登録される。</summary>
    public IReadOnlyList<string> Avatars { get; init; } = [];

    /// <summary>このアセット自体がアバターの場合の名前。</summary>
    public string? AvatarName { get; init; }
}

/// <param name="ReferencePath">参照方式の場所。コピー方式ではnull。</param>
public sealed record Asset(Guid Id, AssetInfo Info, StorageMode Storage, string? ReferencePath, DateTime CreatedAt, int PinOrder = 0)
{
    public bool IsPinned => PinOrder > 0;
}

public sealed record AssetFile(string FullPath, string RelativePath, long Length)
{
    public string Name => Path.GetFileName(FullPath);
    public bool IsPackage => HasPackageName(Name);

    public static bool HasPackageName(string name) => name.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase);
}

/// <summary>登録済みのアセットにファイルを追加した結果。</summary>
/// <param name="Added">追加したファイルの数。</param>
/// <param name="Overwritten">上書きで削除した既存のunitypackageの数。</param>
/// <param name="Skipped">上書きせずに除外した同名のunitypackageの数。</param>
/// <param name="Same">名前と内容が一致したために除外したunitypackageの数。</param>
/// <param name="Warnings">一部を取り込めなかった場合の説明。</param>
public sealed record MergeResult(int Added, int Overwritten, int Skipped, int Same, IReadOnlyList<string> Warnings);

/// <summary>登録や変更ができない場合の例外。メッセージはそのまま画面に出す。</summary>
public sealed class LibraryException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>フォルダの中の1つの圧縮ファイルで起きても、登録全体を中止するもの。</summary>
    public bool AbortsImport { get; init; }
}
