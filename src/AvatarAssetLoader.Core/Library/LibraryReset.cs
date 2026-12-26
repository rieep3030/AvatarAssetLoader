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

    /// <param name="DeletingFrom">アセットのファイルも消す場合の保存場所。</param>
    /// <param name="DataDeleted">登録情報や設定は消し終え、ファイルの残りだけがあるか。</param>
    private sealed record Mark(string? DeletingFrom, bool DataDeleted = false);

    private static string Marker(string dataFolder) => Path.Combine(dataFolder, "reset.json");

    /// <summary>次の起動で消すように印を付け、選んでいればアセットのファイルを消す。この後すぐにアプリを開き直す。</summary>
    /// <exception cref="LibraryException">印を付けられないか、ファイルが使用中。何も消えていない。</exception>
    public static async Task StartAsync(string dataFolder, AssetLibrary library, bool deleteFiles)
    {
        await library.Cleanup;
        if (deleteFiles) await library.Files.DeleteAllAsync(() => Start(new Mark(library.Files.Folder)));
        else Start(new Mark(DeletingFrom: null));

        void Start(Mark mark)
        {
            try
            {
                Save(dataFolder, mark);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new LibraryException($"リセットを開始できませんでした。データは変更されていません。（{ex.Message}）", ex);
            }
        }
    }

    private static void Save(string dataFolder, Mark mark)
    {
        var working = Marker(dataFolder) + ".tmp";
        using (var stream = new FileStream(working, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, mark);
            stream.Flush(flushToDisk: true); // 名前の変更だけが先に残ると、電源が落ちたときに中身が空になる
        }
        File.Move(working, Marker(dataFolder), overwrite: true); // 書きかけの印では始めない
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
            if (Load(marker) is not { } mark)
            {
                Delete(marker); // 読めない印では、何も消さない
                return false;
            }
            if (mark.DataDeleted)
            {
                _ = Task.Run(() => DeleteRemains(dataFolder, mark.DeletingFrom!));
                return false;
            }
            foreach (var file in Files.SelectMany(name => Directory.GetFiles(dataFolder, name))) Delete(file);
            foreach (var folder in Folders) AssetFileStore.TryDelete(Path.Combine(dataFolder, folder)); // 残っても、使ううちに片付くか上書きされる
            if (mark.DeletingFrom is { } assets)
            {
                // ファイルを消している途中で終了していたら、残りを消す。大きいことがあるため、起動を待たせない。
                // 登録情報はもう消さないように、印を書き換えておく
                Save(dataFolder, mark with { DataDeleted = true });
                _ = Task.Run(() => DeleteRemains(dataFolder, assets));
            }
            else Delete(marker);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"リセットを完了できませんでした。データフォルダを使用中のアプリを閉じてから、AvatarAssetLoaderを再起動してください。（{ex.Message}）", ex);
        }
    }

    // 消し終えるまで印を残し、途中で終了したときや、使用中・未接続のときは、次の起動でやり直す
    private static void DeleteRemains(string dataFolder, string folder)
    {
        try
        {
            var current = StorageSettings.Load(Path.Combine(dataFolder, "storage.json")).AssetsFolder ?? Path.Combine(dataFolder, "assets");
            // いま使っている保存場所の残りは、AssetLibraryが登録と照らして消す
            if (AssetFolderMover.IsSameOrInside(folder, current) || new AssetFileStore(folder).DeleteRemains()) Delete(Marker(dataFolder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        {
            // 次の起動でやり直す
        }
    }

    private static Mark? Load(string marker)
    {
        try { return JsonSerializer.Deserialize<Mark>(File.ReadAllText(marker)); }
        catch (JsonException) { return null; }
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
