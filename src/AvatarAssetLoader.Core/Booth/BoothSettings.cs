using System.Text.Json;

namespace AvatarAssetLoader.Core.Booth;

/// <summary>BOOTHとの通信に関する設定。</summary>
public sealed class BoothSettings
{
    /// <summary>登録画面でBOOTHから商品情報を取得する。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>代表画像を小さくして保存する。</summary>
    public bool CompressImages { get; set; } = true;

    public static BoothSettings Load(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? JsonSerializer.Deserialize<BoothSettings>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (JsonException)
        {
            return new() { Enabled = false, CompressImages = false }; // 止めていた可能性があるため、通信も圧縮もしない側に倒す
        }
    }

    public void Save(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var working = filePath + ".tmp";
        File.WriteAllText(working, JsonSerializer.Serialize(this));
        File.Move(working, filePath, overwrite: true);
    }
}
