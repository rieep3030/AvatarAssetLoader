using System.Text.Json;

namespace AvatarAssetLoader.Core.Library;

/// <summary>管理フォルダの場所の設定。</summary>
public sealed class StorageSettings
{
    /// <summary>既定の場所から変えた場合の、アセットの実体の置き場所。</summary>
    public string? AssetsFolder { get; set; }

    /// <summary>
    /// 読めない場合は例外にする。既定の場所として動くと、登録済みのファイルが消えたように見え、
    /// 保存先も2か所に分かれてしまうため。
    /// </summary>
    public static StorageSettings Load(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? JsonSerializer.Deserialize<StorageSettings>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (JsonException ex)
        {
            throw new LibraryException($"保存場所の設定（{filePath}）を読み取れません。", ex);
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
