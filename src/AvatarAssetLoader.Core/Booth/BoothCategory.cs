namespace AvatarAssetLoader.Core.Booth;

/// <summary>BOOTHのカテゴリ名から、初期登録のカテゴリへの対応。</summary>
public static class BoothCategory
{
    /// <returns>対応が明らかでなければnull。利用者に選んでもらう。</returns>
    public static string? ToLibrary(string boothCategory) => boothCategory switch
    {
        "3Dキャラクター" => "アバター",
        "3D衣装" => "衣装",
        "3D髪型" => "髪型",
        "3D装飾品" => "アクセサリー",
        "3Dツール・システム" => "ギミック",
        "3Dテクスチャ" => "テクスチャ",
        "3D環境・ワールド" => "ワールド",
        _ => null,
    };
}
