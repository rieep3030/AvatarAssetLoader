using System.Text.Json;

namespace AvatarAssetLoader.Core.Library;

/// <summary>
/// 初めて起動したときの状態に戻す。データベースなどは使っている間に消せないため、
/// 印のファイルを残してアプリを閉じ、次に起動した直後に消す。
/// </summary>
public static class LibraryReset
{
    // アプリが作るものだけを消す。アセットのファイル（assets）は、残すことを選べるため含めない
    private static readonly string[] Files =
        ["library.db", "library.db-*", "library.v*.db", "projects.json*", "bridge.json*", "booth.json*", "appearance.json*", "window.json*", "update.json*", "storage.json*"];
    private static readonly string[] Folders = ["logs", "booth", "temp", "updates"];

    private static string Marker(string dataFolder) => Path.Combine(dataFolder, "reset.json");

    /// <summary>次の起動で消すように印を付け、選んでいればアセットのファイルを消す。この後すぐにアプリを開き直す。</summary>
    /// <exception cref="LibraryException">印を付けられないか、ファイルが使用中。何も消えていない。</exception>
    public static async Task StartAsync(string dataFolder, AssetLibrary library, bool deleteFiles)
    {
        await library.Cleanup;
        if (deleteFiles) await library.Files.DeleteAllAsync(() => Mark(dataFolder, library.Files.Folder));
        else Mark(dataFolder, null);
    }

    private static void Mark(string dataFolder, string? deletingFrom)
    {
        try
        {
            var working = Marker(dataFolder) + ".tmp";
            File.WriteAllText(working, JsonSerializer.Serialize(deletingFrom));
            File.Move(working, Marker(dataFolder), overwrite: true); // 書きかけの印では始めない
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"リセットを始められませんでした。データは変わっていません。（{ex.Message}）", ex);
        }
    }

    /// <summary>印があれば、登録情報や設定を消す。データを開く前に呼ぶ。</summary>
    /// <returns>消したらtrue。</returns>
    /// <exception cref="LibraryException">消せないものがある。印は残るため、次の起動でやり直す。</exception>
    public static bool Finish(string dataFolder)
    {
        var marker = Marker(dataFolder);
        if (!File.Exists(marker)) return false;
        try
        {
            var deletingFrom = ReadMark(marker);
            foreach (var file in Files.SelectMany(name => Directory.GetFiles(dataFolder, name))) Delete(file);
            foreach (var folder in Folders) AssetFileStore.TryDelete(Path.Combine(dataFolder, folder)); // 残っても、使ううちに片付くか上書きされる
            Delete(marker);
            // 消している途中で終了していたら、残りを消す。大きいことがあるため、起動を待たせない
            if (deletingFrom is not null) _ = Task.Run(() => new AssetFileStore(deletingFrom).DeleteAbandoned());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"リセットを終えられませんでした。データの場所を開いているアプリを閉じて、もう一度起動してください。（{ex.Message}）", ex);
        }
    }

    private static string? ReadMark(string marker)
    {
        try { return JsonSerializer.Deserialize<string?>(File.ReadAllText(marker)); }
        catch (JsonException) { return null; } // 中身が壊れていても、リセットすることは決まっている
    }

    // 閉じた直後は、ウイルス対策ソフトなどがまだ開いていて失敗することがある
    private static void Delete(string file)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                File.Delete(file);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 10)
            {
                Thread.Sleep(300);
            }
        }
    }
}
