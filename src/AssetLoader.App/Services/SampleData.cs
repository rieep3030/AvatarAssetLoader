using AssetLoader.Models;

namespace AssetLoader.Services;

/// <summary>画面試作用の架空データ。実在の商品・ショップとは無関係。</summary>
public static class SampleData
{
    private static readonly PackageEntry ShaderOld = new("a1", "Assets/CommonShader/Toon.shader", "h1");
    private static readonly PackageEntry ShaderNew = new("a1", "Assets/CommonShader/Toon.shader", "h2");

    public static IReadOnlyList<Asset> Assets { get; } =
    [
        new() { Title = "サンプルアバター「ミナト」", Shop = "見本工房", Category = "アバター", Tint = "#4F7CAC", BoothId = 1000001,
            Tags = ["PC", "Quest"], Files = [new("Minato_v1.3.unitypackage", "84.2 MB", new PackageEntry("b1", "Assets/Minato/Minato.fbx", "m1"), ShaderOld), new("Minato_Texture.png", "12.0 MB")] },
        new() { Title = "サンプルアバター「ユズ」", Shop = "例示堂", Category = "アバター", Tint = "#C98B2B", BoothId = 1000002,
            Tags = ["PC"], Files = [new("Yuzu_v2.0.unitypackage", "101.5 MB", new PackageEntry("b2", "Assets/Yuzu/Yuzu.fbx", "y1"))] },
        new() { Title = "レインコートセット", Shop = "見本工房", Category = "衣装", Tint = "#2F8F83", BoothId = 1000003,
            Avatars = ["ミナト", "ユズ"], Tags = ["雨", "アウター"], Memo = "ユズ用は袖のウェイトを調整済み。",
            Files = [new("Raincoat_Minato.unitypackage", "36.8 MB", new PackageEntry("c1", "Assets/Raincoat/Minato.prefab", "r1"), ShaderNew), new("Raincoat_Yuzu.unitypackage", "37.1 MB", new PackageEntry("c2", "Assets/Raincoat/Yuzu.prefab", "r2"), ShaderNew), new("Raincoat_Color.psd", "58.4 MB")] },
        new() { Title = "編み込みニット", Shop = "仮名衣料", Category = "衣装", Tint = "#A4574F", BoothId = 1000004, Storage = StorageMode.Reference,
            Avatars = ["ミナト"], Tags = ["冬"], Files = [new("Knit_Minato.unitypackage", "22.9 MB", new PackageEntry("d1", "Assets/Knit/Knit.prefab", "k1"))] },
        new() { Title = "ショートボブヘア", Shop = "仮名衣料", Category = "髪型", Tint = "#7A6BA8", BoothId = 1000005,
            Avatars = ["ユズ"], Tags = ["揺れもの"], Files = [new("ShortBob.unitypackage", "9.6 MB", new PackageEntry("e1", "Assets/Hair/ShortBob.prefab", "s1"))] },
        new() { Title = "丸眼鏡", Shop = "例示堂", Category = "アクセサリー", Tint = "#5E6B73",
            Avatars = ["ミナト", "ユズ"], Files = [new("RoundGlasses.unitypackage", "1.4 MB", new PackageEntry("f1", "Assets/Glasses/Round.prefab", "g1"))] },
        new() { Title = "ランタンギミック", Shop = "見本工房", Category = "ギミック", Tint = "#B5772E", BoothId = 1000007,
            Tags = ["ライト"], Files = [new("Lantern.unitypackage", "4.7 MB", new PackageEntry("g1", "Assets/Lantern/Lantern.prefab", "l1"))] },
        new() { Title = "海辺の小屋ワールド", Shop = "例示堂", Category = "ワールド", Tint = "#3D7FA6", BoothId = 1000008, Storage = StorageMode.Reference,
            Files = [new("SeasideHut.unitypackage", "412.0 MB", new PackageEntry("h1", "Assets/Hut/Hut.unity", "w1"))] },
    ];

    public static IReadOnlyList<BoothCandidate> Candidates { get; } =
    [
        new(1000011, "セーラーワンピース【3アバター対応】", "見本工房", "衣装"),
        new(1000012, "セーラー襟ブラウス", "仮名衣料", "衣装"),
        new(1000013, "セーラー帽", "例示堂", "アクセサリー"),
    ];
}
