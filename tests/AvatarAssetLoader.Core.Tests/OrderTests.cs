using AvatarAssetLoader.Core.Library;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.Core.Tests;

public sealed class OrderTests : TempFolder
{
    private string DbPath => Path.Combine(Root, "library.db");

    [Fact]
    public void 並べ替えた順番が残り_追加は末尾に入る()
    {
        using (var store = new LibraryStore(DbPath))
            store.SetCategoryOrder([.. store.GetCategories().Reverse()]);

        using var reopened = new LibraryStore(DbPath);
        reopened.AddCategory("シェーダー");
        Assert.Equal(["その他", "ワールド", "テクスチャ", "ギミック", "アクセサリー", "髪型", "衣装", "アバター", "シェーダー"], reopened.GetCategories());
    }

    [Fact]
    public void ピン止めは先頭に来て_外すと元の位置に戻る()
    {
        using var store = new LibraryStore(DbPath);
        store.AddCategory("シェーダー");
        store.AddCategory("小物");
        var before = store.GetCategories();
        store.PinCategory("小物", true);
        store.PinCategory("シェーダー", true);
        Assert.Equal(["シェーダー", "小物", "アバター", "衣装"], store.GetCategories().Take(4));

        store.PinCategory("小物", false);
        store.PinCategory("シェーダー", false);
        Assert.Equal(before, store.GetCategories());
    }

    [Fact]
    public void 一部だけ並べ替えても_ほかの位置は変わらない()
    {
        using var store = new LibraryStore(DbPath);
        store.SetCategoryOrder(["ギミック", "衣装", "アバター"]);
        Assert.Equal(["ギミック", "衣装", "髪型", "アクセサリー", "アバター", "テクスチャ", "ワールド", "その他"], store.GetCategories());
    }

    [Fact]
    public void 改名しても順番と色とピン止めが残る()
    {
        using var store = new LibraryStore(DbPath);
        store.AddCategory("シェーダー");
        store.PinCategory("シェーダー", true);
        var before = store.GetCategoryDetails();
        store.RenameCategory("シェーダー", "質感");
        Assert.Equal(before.Select(c => c.Name == "シェーダー" ? c with { Name = "質感" } : c), store.GetCategoryDetails());

        // 最初からあるカテゴリの名前にすると、ピン止めは外れる
        store.DeleteCategory("衣装", null);
        store.RenameCategory("質感", "衣装");
        Assert.DoesNotContain(store.GetCategoryDetails(), c => c.IsPinned);
    }

    [Fact]
    public void 最初からあるカテゴリのピン止めは_開くと外れて元の位置に戻る()
    {
        IReadOnlyList<string> before;
        using (var store = new LibraryStore(DbPath))
        {
            store.AddCategory("シェーダー");
            store.SetCategoryOrder([.. store.GetCategories().Reverse()]);
            before = store.GetCategories();
            store.PinCategory("衣装", true);
            store.PinCategory("アバター", true);
            store.PinCategory("シェーダー", true);
        }

        using var reopened = new LibraryStore(DbPath);
        Assert.Equal(["シェーダー"], reopened.GetCategoryDetails().Where(c => c.IsPinned).Select(c => c.Name));
        reopened.PinCategory("シェーダー", false);
        Assert.Equal(before, reopened.GetCategories());
    }

    [Fact]
    public void 並べ替えとピン止めで色は変わらない()
    {
        using var store = new LibraryStore(DbPath);
        var before = store.GetCategoryDetails().ToDictionary(c => c.Name, c => c.Color);
        store.SetCategoryOrder([.. store.GetCategories().Reverse()]);
        store.PinCategory("衣装", true);
        Assert.Equal(before.OrderBy(c => c.Key), store.GetCategoryDetails().ToDictionary(c => c.Name, c => c.Color).OrderBy(c => c.Key));
    }

    [Fact]
    public void 対応アバターのピン止めは_1つにまとめても残る()
    {
        using var store = new LibraryStore(DbPath);
        store.Add(new Asset(Guid.NewGuid(), new AssetInfo { Title = "衣装", Category = "衣装", Avatars = ["ミナト", "みなと", "アオ"] }, StorageMode.Reference, Root, DateTime.UtcNow));
        store.PinAvatar("ミナト", true);
        Assert.Equal("ミナト", store.GetAvatars()[0].Name);

        store.RenameAvatar(store.GetAvatars().Single(a => a.Name == "みなと").Id, "ミナト");
        Assert.True(store.GetAvatars().Single(a => a.Name == "ミナト").IsPinned);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public void 対応アバターのピン止めは_編集で1つにまとめても残る(bool own, bool target, bool expected)
    {
        using var store = new LibraryStore(DbPath);
        var id = Guid.NewGuid();
        store.Add(new Asset(id, new AssetInfo { Title = "本体", Category = "アバター", AvatarName = "みなと" }, StorageMode.Reference, Root, DateTime.UtcNow));
        store.Add(new Asset(Guid.NewGuid(), new AssetInfo { Title = "衣装", Category = "衣装", Avatars = ["ミナト"] }, StorageMode.Reference, Root, DateTime.UtcNow));
        store.PinAvatar("みなと", own);
        store.PinAvatar("ミナト", target);

        store.Update(id, store.GetAssets().Single(a => a.Id == id).Info with { AvatarName = "ミナト" });
        var avatar = Assert.Single(store.GetAvatars());
        Assert.Equal((id, expected), (avatar.AssetId, avatar.IsPinned));
    }

    [Fact]
    public void 前の形式のデータは_控えを作ってから更新する()
    {
        using (var store = new LibraryStore(DbPath)) store.AddCategory("シェーダー");
        Execute(DbPath, "ALTER TABLE categories DROP COLUMN color; ALTER TABLE categories DROP COLUMN pinned; ALTER TABLE avatars DROP COLUMN pinned; ALTER TABLE assets DROP COLUMN pinned; PRAGMA user_version = 1");

        using (var store = new LibraryStore(DbPath))
        {
            Assert.Equal("シェーダー", store.GetCategories()[^1]);
            Assert.Equal(Enumerable.Range(0, 9), store.GetCategoryDetails().Select(c => c.Color));
        }
        var backup = Path.Combine(Root, "library.v1.db");
        Assert.Equal(1L, Execute(backup, "PRAGMA user_version"));
        Assert.Equal(9L, Execute(backup, "SELECT COUNT(*) FROM categories"));
    }

    [Fact]
    public void アセットのピン止めは_編集しても残る()
    {
        var id = Guid.NewGuid();
        using (var store = new LibraryStore(DbPath))
        {
            store.Add(new Asset(id, new AssetInfo { Title = "衣装", Category = "衣装" }, StorageMode.Reference, Root, DateTime.UtcNow));
            Assert.False(store.GetAssets()[0].IsPinned);
            store.PinAsset(id, true);
            store.Update(id, store.GetAssets()[0].Info with { Title = "変更後" });
        }
        using (var store = new LibraryStore(DbPath))
        {
            Assert.True(store.GetAssets()[0].IsPinned);
            store.PinAsset(id, false);
            Assert.False(store.GetAssets()[0].IsPinned);
        }
    }

    [Fact]
    public void アセットのピン止めは最後に加わり_並べ替えた順番が残る()
    {
        Guid[] ids = [.. Enumerable.Range(0, 4).Select(_ => Guid.NewGuid())];
        Guid[] Pinned(LibraryStore store) => [.. store.GetAssets().Where(a => a.IsPinned).OrderBy(a => a.PinOrder).Select(a => a.Id)];
        using (var store = new LibraryStore(DbPath))
        {
            foreach (var id in ids) store.Add(new Asset(id, new AssetInfo { Title = "衣装", Category = "衣装" }, StorageMode.Reference, Root, DateTime.UtcNow));
            foreach (var i in new[] { 2, 0, 1 }) store.PinAsset(ids[i], true);
            Assert.Equal([ids[2], ids[0], ids[1]], Pinned(store));
            store.SetPinnedAssetOrder([ids[1], ids[2], ids[0], ids[3]]); // ピン止めしていないものは変わらない
        }
        using (var store = new LibraryStore(DbPath))
        {
            Assert.Equal([ids[1], ids[2], ids[0]], Pinned(store));
            store.PinAsset(ids[1], false);
            store.PinAsset(ids[1], true); // 付け直すと最後に入る
            Assert.Equal([ids[2], ids[0], ids[1]], Pinned(store));
        }
    }

    [Fact]
    public void 対応アバターのピン止めは最後に加わり_並べ替えた順番が残る()
    {
        string[] Names(LibraryStore store) => [.. store.GetAvatars().Select(a => a.Name)];
        using (var store = new LibraryStore(DbPath))
        {
            store.Add(new Asset(Guid.NewGuid(), new AssetInfo { Title = "衣装", Category = "衣装", Avatars = ["A", "B", "C", "D"] }, StorageMode.Reference, Root, DateTime.UtcNow));
            foreach (var name in new[] { "C", "A", "B" }) store.PinAvatar(name, true);
            Assert.Equal(["C", "A", "B", "D"], Names(store));
            store.SetPinnedAvatarOrder(["B", "C", "A", "D"]); // ピン止めしていないものは変わらない
            Assert.Equal([true, true, true, false], store.GetAvatars().Select(a => a.IsPinned));
        }
        using (var store = new LibraryStore(DbPath))
        {
            Assert.Equal(["B", "C", "A", "D"], Names(store));
            store.PinAvatar("B", false);
            store.PinAvatar("B", true); // 付け直すと最後に入る
            Assert.Equal(["C", "A", "B", "D"], Names(store));
        }
        Execute(DbPath, "UPDATE avatars SET pinned = 1 WHERE pinned > 0"); // v1.2.0までは、どれも1を入れていた
        using (var store = new LibraryStore(DbPath))
        {
            store.PinAvatar("D", true);
            Assert.Equal(["A", "B", "C", "D"], Names(store));
        }
    }

    [Fact]
    public void 新しく作ったときは控えを作らない()
    {
        using (new LibraryStore(DbPath)) { }
        Assert.Equal([DbPath], Directory.GetFiles(Root));
    }

    private static object? Execute(string path, string sql)
    {
        using var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
