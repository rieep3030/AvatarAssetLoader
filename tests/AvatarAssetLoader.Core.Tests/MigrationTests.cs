using AvatarAssetLoader.Core.Library;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.Core.Tests;

/// <summary>
/// 実際の古い版で作ったデータを開く。Data/library-v1.dbはv0.5.1-pre.1、library-v2.dbはv0.8.0-pre.1のコードで、架空の内容を登録して作った。
/// 今のコードで作ったものから戻すと、形式を変えたときに見本も一緒に変わり、移行の失敗に気付けない。
/// </summary>
public class MigrationTests : TempFolder
{
    private string CopyOf(string name)
    {
        var path = Path.Combine(Root, "library.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Data", name), path);
        return path;
    }

    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    [Theory]
    [InlineData("library-v1.db")]
    [InlineData("library-v2.db")]
    public void 古い版のデータを開いても登録した内容が残る(string name)
    {
        using var store = new LibraryStore(CopyOf(name));
        var assets = store.GetAssets();
        Assert.Equal([Id(3), Id(2), Id(1)], assets.Select(a => a.Id));

        var (shader, dress, avatar) = (assets[0], assets[1], assets[2]);
        Assert.Equal((StorageMode.Reference, @"D:\素材\シェーダー", "シェーダー"), (shader.Storage, shader.ReferencePath, shader.Info.Category));
        Assert.Equal((StorageMode.Copy, null, "見本ショップ", "1行目\n2行目"), (dress.Storage, dress.ReferencePath, dress.Info.Shop, dress.Info.Memo));
        Assert.Equal(["和服", "Quest対応"], dress.Info.Tags);
        Assert.Equal(["カエデ", "ミナト"], dress.Info.Avatars.Order());
        Assert.Equal((1234567, "ミナト"), (avatar.Info.BoothId, avatar.Info.AvatarName));
        Assert.Equal(new DateTime(2026, 12, 1, 3, 4, 5, DateTimeKind.Utc), avatar.CreatedAt.ToUniversalTime());

        Assert.Equal(["カエデ", "ミナト"], store.GetAvatars().Select(a => a.Name).Order());
        Assert.Equal(9, store.GetCategories().Count);
        // 開いた後も、登録と変更ができる
        store.Update(dress.Id, dress.Info with { Title = "変更後" });
        Assert.Equal("変更後", store.GetAssets().Single(a => a.Id == dress.Id).Info.Title);
    }

    [Fact]
    public void 並び順とピン止めも残る()
    {
        using var store = new LibraryStore(CopyOf("library-v2.db"));
        Assert.Equal("シェーダー", store.GetCategories()[0]);
        Assert.Equal("衣装", store.GetCategories()[^1]);
        Assert.Equal(["シェーダー"], store.GetCategoryDetails().Where(c => c.IsPinned).Select(c => c.Name));
        Assert.Equal(["カエデ"], store.GetAvatars().Where(a => a.IsPinned).Select(a => a.Name));
    }

    [Fact]
    public void 版2のデータは_控えを作ってからアセットのピン止めを足す()
    {
        var path = CopyOf("library-v2.db");
        using (var store = new LibraryStore(path)) Assert.DoesNotContain(store.GetAssets(), a => a.IsPinned);

        var backup = Path.Combine(Root, "library.v2.db");
        Assert.Equal([path, backup], Directory.GetFiles(Root).Order());
        using var db = new SqliteConnection($"Data Source={backup};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM assets) * 100 + (SELECT user_version FROM pragma_user_version)";
        Assert.Equal(302L, command.ExecuteScalar());
    }

    [Fact]
    public void 新しい版で作られたデータは開かず変えない()
    {
        var path = CopyOf("library-v2.db");
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            command.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(path);
        Assert.Throws<LibraryException>(() => new LibraryStore(path));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(Root));
    }
}
