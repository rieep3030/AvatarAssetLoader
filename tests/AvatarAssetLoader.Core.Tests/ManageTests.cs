using AvatarAssetLoader.Core.Library;

namespace AvatarAssetLoader.Core.Tests;

public class ManageTests : TempFolder
{
    private readonly LibraryStore _store;

    public ManageTests() => _store = new LibraryStore(Path.Combine(Root, "library.db"));

    protected override void BeforeDelete() => _store.Dispose();

    private Guid Add(string title, string category = "衣装", string? avatarName = null, params string[] avatars)
    {
        var info = new AssetInfo { Title = title, Category = category, AvatarName = avatarName, Avatars = avatars };
        var asset = new Asset(Guid.NewGuid(), info, StorageMode.Reference, "x", DateTime.UtcNow);
        _store.Add(asset);
        return asset.Id;
    }

    private AssetInfo Get(string title) => _store.GetAssets().Single(a => a.Info.Title == title).Info;
    private Guid AvatarId(string name) => _store.GetAvatars().Single(a => a.Name == name).Id;
    private string[] AvatarNames => [.. _store.GetAvatars().Select(a => a.Name)];

    [Fact]
    public void カテゴリの改名は並び順とアセットを引き継ぐ()
    {
        Add("コート");
        var before = _store.GetCategories().ToList();
        _store.RenameCategory("衣装", " 服 ");
        Assert.Equal(before.Select(c => c == "衣装" ? "服" : c), _store.GetCategories());
        Assert.Equal("服", Get("コート").Category);
    }

    [Fact]
    public void カテゴリの改名で受け付けないもの()
    {
        Assert.Contains("すでにあります", Assert.Throws<LibraryException>(() => _store.RenameCategory("衣装", "髪型")).Message);
        Assert.Throws<LibraryException>(() => _store.RenameCategory("衣装", " "));
        Assert.Throws<LibraryException>(() => _store.RenameCategory("アバター", "本体"));
        Assert.Contains("衣装", _store.GetCategories());
    }

    [Fact]
    public void 絞り込まない項目の名前はカテゴリにもアバターにも使えない()
    {
        Add("コート", avatars: "ミナト");
        Assert.Throws<LibraryException>(() => _store.RenameCategory("衣装", " すべて "));
        Assert.Throws<LibraryException>(() => _store.AddCategory("すべて"));
        Assert.Throws<LibraryException>(() => _store.RenameAvatar(AvatarId("ミナト"), "すべて"));
        Assert.Throws<LibraryException>(() => Add("a", "すべて"));
        Assert.Throws<LibraryException>(() => Add("b", avatars: "すべて"));
        Assert.Throws<LibraryException>(() => Add("c", "アバター", "すべて"));
        Assert.Single(_store.GetAssets());
        Assert.Equal(["ミナト"], AvatarNames);
        Assert.DoesNotContain("すべて", _store.GetCategories());
    }

    [Fact]
    public void すでに使われていた名前は開くときに直す()
    {
        var path = Path.Combine(Root, "old.db");
        using (var old = new LibraryStore(path)) old.Add(new Asset(Guid.NewGuid(), new AssetInfo { Title = "a", Category = "衣装", Avatars = ["ミナト"] }, StorageMode.Reference, "x", DateTime.UtcNow));
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO categories SELECT 'すべて', sort_order, color, pinned FROM categories WHERE name = '衣装';
                INSERT INTO categories SELECT 'すべて (2)', sort_order, color, pinned FROM categories WHERE name = '髪型';
                UPDATE assets SET category = 'すべて';
                UPDATE avatars SET name = 'すべて';
                """;
            command.ExecuteNonQuery();
        }
        using var store = new LibraryStore(path);
        var info = Assert.Single(store.GetAssets()).Info;
        Assert.Equal("すべて (3)", info.Category);
        Assert.Equal(["すべて (2)"], info.Avatars);
        Assert.DoesNotContain("すべて", store.GetCategories());
    }

    [Fact]
    public void 新しいカテゴリは登録できたときだけ増える()
    {
        Add("本体", "アバター", "ミナト");
        Assert.Throws<LibraryException>(() => Add("別の本体", "新しい分類", "ミナト"));
        Assert.DoesNotContain("新しい分類", _store.GetCategories());
        Add("a", "新しい分類");
        Assert.Contains("新しい分類", _store.GetCategories());
    }

    [Fact]
    public void カテゴリの削除はアセットを移してから行う()
    {
        Add("コート");
        Assert.Contains("移動先", Assert.Throws<LibraryException>(() => _store.DeleteCategory("衣装", null)).Message);
        Assert.Throws<LibraryException>(() => _store.DeleteCategory("衣装", "衣装"));
        Assert.Throws<LibraryException>(() => _store.DeleteCategory("衣装", "アバター"));
        Assert.Throws<LibraryException>(() => _store.DeleteCategory("アバター", "衣装"));
        Assert.Equal("衣装", Get("コート").Category);

        _store.DeleteCategory("衣装", "その他");
        Assert.Equal("その他", Get("コート").Category);
        Assert.DoesNotContain("衣装", _store.GetCategories());
        _store.DeleteCategory("髪型", null);
        Assert.DoesNotContain("髪型", _store.GetCategories());
    }

    [Fact]
    public void 移動先がなければ削除も取り消される()
    {
        Add("コート");
        Assert.ThrowsAny<Exception>(() => _store.DeleteCategory("衣装", "ない"));
        Assert.Equal("衣装", Get("コート").Category);
        Assert.Contains("衣装", _store.GetCategories());
    }

    [Fact]
    public void アバターの改名は衣装と本体に反映される()
    {
        Add("本体", "アバター", "ミナト");
        Add("コート", "衣装", null, "ミナト");
        _store.RenameAvatar(AvatarId("ミナト"), "ミナト改");
        Assert.Equal("ミナト改", Get("本体").AvatarName);
        Assert.Equal(["ミナト改"], Get("コート").Avatars);
        Assert.Throws<LibraryException>(() => _store.RenameAvatar(AvatarId("ミナト改"), " "));
    }

    [Theory]
    [InlineData("minato", "Minato")] // 本体のある方を、名前だけの方へ
    [InlineData("typo", "MINATO")]   // 名前だけの方を、本体のある方へ
    public void 同じ名前への改名は1つにまとめる(string from, string to)
    {
        Add("本体", "アバター", "minato");
        Add("A", "衣装", null, "minato", "typo");
        Add("B", "衣装", null, "typo");
        if (from == "minato") _store.RenameAvatar(AvatarId("typo"), "Minato2");
        var target = from == "minato" ? "Minato2" : to;

        _store.RenameAvatar(AvatarId(from), target);
        Assert.Equal([target], AvatarNames);
        Assert.Equal(target, Get("本体").AvatarName);
        Assert.Equal([target], Get("A").Avatars);
        Assert.Equal([target], Get("B").Avatars);
    }

    [Fact]
    public void 本体が2つになるまとめ方はできない()
    {
        Add("本体1", "アバター", "ミナト");
        Add("本体2", "アバター", "ユズ");
        Assert.Contains("まとめられません", Assert.Throws<LibraryException>(() => _store.RenameAvatar(AvatarId("ユズ"), "ミナト")).Message);
        Assert.Equal(["ミナト", "ユズ"], AvatarNames);
    }

    [Fact]
    public void アバターの削除は対応だけを外し_本体があれば断る()
    {
        Add("本体", "アバター", "ミナト");
        Add("コート", "衣装", null, "ミナト", "ユズ");
        _store.DeleteAvatar(AvatarId("ユズ"));
        Assert.Equal(["ミナト"], Get("コート").Avatars);
        Assert.Throws<LibraryException>(() => _store.DeleteAvatar(AvatarId("ミナト")));
        Assert.Equal(["ミナト"], AvatarNames);
    }
}
