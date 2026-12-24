using System.Text.Json;

namespace AvatarAssetLoader.Core;

/// <summary>見た目の設定。</summary>
public sealed class AppearanceSettings
{
    /// <summary>テーマ色の名前。知らない名前なら既定の色を使う。</summary>
    public string Accent { get; set; } = "blue";

    /// <summary>light・dark・system。知らない値ならsystemと同じく、Windowsの設定に従う。</summary>
    public string Mode { get; set; } = "system";

    /// <summary>一覧の並び順。知らない値なら、追加日の新しい順にする。</summary>
    public string Sort { get; set; } = "added-desc";

    /// <summary>読めない場合は既定に戻す。見た目だけの設定で、起動を止めないため。</summary>
    public static AppearanceSettings Load(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? JsonSerializer.Deserialize<AppearanceSettings>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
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
