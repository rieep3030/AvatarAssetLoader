using System.Text.Json;

namespace AvatarAssetLoader.Core.Library;

/// <summary>管理フォルダの場所の設定。</summary>
public sealed class StorageSettings
{
    /// <summary>既定の場所から変えた場合の、アセットの実体の置き場所。</summary>
    public string? AssetsFolder { get; set; }

    /// <summary>移している途中の移動先。移し終えるか、やめるとnullに戻る。</summary>
    public string? MovingTo { get; set; }

    /// <summary>
    /// 読めない場合は例外にする。既定の場所として動くと、登録済みのファイルが消えたように見え、
    /// 保存先も2か所に分かれてしまうため。
    /// </summary>
    public static StorageSettings Load(string filePath)
    {
        try
        {
            // 控えだけがあるのは、壊れた本体を消した後に、控えの名前を変えていないとき
            if (!File.Exists(filePath) && File.Exists(filePath + ".bak")) throw new JsonException("The settings file is missing.");
            return File.Exists(filePath) ? JsonSerializer.Deserialize<StorageSettings>(File.ReadAllText(filePath)) ?? new() : new();
        }
        catch (JsonException ex)
        {
            var steps = File.Exists(filePath + ".bak")
                ? (File.Exists(filePath) ? "storage.jsonを削除し、" : "") + "同じフォルダのstorage.json.bakの名前をstorage.jsonに変えてから、もう一度起動してください。"
                : "保存場所を変更したことがある場合は、このファイルを削除しないでください。登録済みのファイルを参照できなくなります。保存場所を変更したことがない場合のみ、このファイルを削除してアプリを再起動してください。";
            throw new LibraryException($"保存場所の設定を読み取れません。\n{filePath}\n\n{steps}", ex);
        }
    }

    public void Save(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        Write(filePath);
        try
        {
            Write(filePath + ".bak"); // 壊れたときに戻せるよう、同じ内容の控えを残す
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 設定はもう変わっている。失敗として伝えると、呼び出し側が新しい場所のファイルを消してしまう
        }
    }

    private void Write(string filePath)
    {
        var working = filePath + ".tmp";
        using (var stream = new FileStream(working, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, this);
            stream.Flush(flushToDisk: true); // 名前の変更だけが先に残ると、電源が落ちたときに中身が空になる
        }
        File.Move(working, filePath, overwrite: true);
    }
}
