using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AvatarAssetLoader.Core.Library;

/// <summary>アセット・アバター・カテゴリの保存先（SQLite）。</summary>
public sealed class LibraryStore : IDisposable
{
    public const string AvatarCategory = "アバター";

    /// <summary>一覧の先頭に置く、絞り込まないときの項目。カテゴリとアバターの名前には使えない。</summary>
    public const string All = "すべて";

    // 最初からあるカテゴリ
    private static readonly string[] DefaultCategories = [AvatarCategory, "衣装", "髪型", "アクセサリー", "ギミック", "テクスチャ", "ワールド", "その他"];
    private const int SchemaVersion = 3;

    private readonly SqliteConnection _db;

    public LibraryStore(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = filePath, ForeignKeys = true, Pooling = false }.ToString());
        try
        {
            _db.Open();
            Prepare(filePath);
            FixReservedNames();
            UnpinDefaultCategories();
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    public void Dispose() => _db.Dispose();

    private void Prepare(string filePath)
    {
        var version = Convert.ToInt32(Command("PRAGMA user_version").ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version == SchemaVersion) return;
        if (version > SchemaVersion) throw new LibraryException("このデータは、より新しいバージョンのAvatarAssetLoaderで作られています。新しいバージョンで開いてください。");

        if (version > 0) Backup(Path.ChangeExtension(filePath, $".v{version}.db"));
        using var transaction = _db.BeginTransaction();
        if (version == 0) CreateTables(transaction);
        if (version < 2)
            Command("""
                ALTER TABLE categories ADD COLUMN color INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE categories ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE avatars ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;
                UPDATE categories SET color = (SELECT COUNT(*) FROM categories c WHERE c.sort_order < categories.sort_order);
                """, transaction).ExecuteNonQuery();
        Command("ALTER TABLE assets ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0", transaction).ExecuteNonQuery();
        Command($"PRAGMA user_version = {SchemaVersion}", transaction).ExecuteNonQuery();
        transaction.Commit();
    }

    // v0.8.0-pre.1までは「すべて」という名前を付けられ、付けると画面から操作できなくなった
    private void FixReservedNames()
    {
        var categories = GetCategories();
        if (categories.Contains(All)) RenameCategory(All, FreeName(categories));
        var avatars = GetAvatars();
        if (avatars.FirstOrDefault(a => a.Name == All) is { } avatar) RenameAvatar(avatar.Id, FreeName(avatars.Select(a => a.Name).ToList()));

        static string FreeName(IReadOnlyList<string> used) => Enumerable.Range(2, used.Count + 1).Select(i => $"{All} ({i})").First(n => !used.Contains(n));
    }

    // v1.2.0-rc.1までは、最初からあるカテゴリもピン止めできた
    private void UnpinDefaultCategories()
    {
        foreach (var name in GetCategoryDetails().Where(c => c.IsPinned && !CanPinCategory(c.Name)).Select(c => c.Name)) PinCategory(name, false);
    }

    /// <summary>ピン止めできるカテゴリか。最初からあるものは除く。追加したかの記録はないため、名前で見分ける。</summary>
    public static bool CanPinCategory(string name) => !DefaultCategories.Contains(name);

    private static void CheckName(string name)
    {
        if (name.Length == 0) throw new LibraryException("新しい名前を入力してください。");
        if (name == All) throw new LibraryException($"「{All}」は名前に使えません。別の名前を入力してください。");
    }

    /// <summary>形式を変える前の控えを作る。前の版へ戻すときに使う。</summary>
    private void Backup(string path)
    {
        using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        backup.Open();
        _db.BackupDatabase(backup);
    }

    private void CreateTables(SqliteTransaction transaction)
    {
        Command("""
            CREATE TABLE categories (name TEXT PRIMARY KEY, sort_order INTEGER NOT NULL);
            CREATE TABLE assets (
                id TEXT PRIMARY KEY, title TEXT NOT NULL, shop TEXT NOT NULL, category TEXT NOT NULL REFERENCES categories(name),
                booth_id INTEGER, storage_mode TEXT NOT NULL, reference_path TEXT, memo TEXT NOT NULL, created_at TEXT NOT NULL);
            CREATE TABLE avatars (
                id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, asset_id TEXT REFERENCES assets(id) ON DELETE SET NULL);
            CREATE TABLE asset_avatars (
                asset_id TEXT NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
                avatar_id TEXT NOT NULL REFERENCES avatars(id) ON DELETE CASCADE, PRIMARY KEY (asset_id, avatar_id));
            CREATE TABLE asset_tags (
                asset_id TEXT NOT NULL REFERENCES assets(id) ON DELETE CASCADE, tag TEXT NOT NULL, PRIMARY KEY (asset_id, tag));
            """, transaction).ExecuteNonQuery();
        foreach (var name in DefaultCategories)
            Command("INSERT INTO categories SELECT $name, COUNT(*) + 1 FROM categories", transaction, ("$name", name)).ExecuteNonQuery();
    }

    // ---- 読み取り

    public IReadOnlyList<string> GetCategories() => GetCategoryDetails().Select(c => c.Name).ToList();

    /// <summary>ピン止めしたもの、残りの順に、それぞれ並べ替えた順番で返す。</summary>
    public IReadOnlyList<Category> GetCategoryDetails() =>
        Read("SELECT name, color, pinned FROM categories ORDER BY pinned DESC, sort_order", r => new Category(r.GetString(0), r.GetInt32(1), r.GetBoolean(2)));

    /// <summary>ピン止めしたものを並べ替えた順番で、残りを名前順で返す。</summary>
    public IReadOnlyList<Avatar> GetAvatars() =>
        Read("SELECT id, name, asset_id, pinned FROM avatars ORDER BY pinned = 0, pinned, name", r => new Avatar(Guid.Parse(r.GetString(0)), r.GetString(1), r.IsDBNull(2) ? null : Guid.Parse(r.GetString(2)), r.GetBoolean(3)));

    /// <summary>新しく登録した順に返す。</summary>
    public IReadOnlyList<Asset> GetAssets()
    {
        var tags = Read("SELECT asset_id, tag FROM asset_tags ORDER BY rowid", r => (Id: r.GetString(0), Value: r.GetString(1))).ToLookup(x => x.Id, x => x.Value);
        var avatars = Read("SELECT x.asset_id, a.name FROM asset_avatars x JOIN avatars a ON a.id = x.avatar_id ORDER BY a.name", r => (Id: r.GetString(0), Value: r.GetString(1))).ToLookup(x => x.Id, x => x.Value);
        var self = GetAvatars().Where(a => a.AssetId is not null).ToDictionary(a => a.AssetId!.Value, a => a.Name);

        return Read("SELECT id, title, shop, category, booth_id, storage_mode, reference_path, memo, created_at, pinned FROM assets ORDER BY created_at DESC, rowid DESC", r =>
        {
            var id = Guid.Parse(r.GetString(0));
            return new Asset(id, new AssetInfo
            {
                Title = r.GetString(1),
                Shop = r.GetString(2),
                Category = r.GetString(3),
                BoothId = r.IsDBNull(4) ? null : r.GetInt32(4),
                Memo = r.GetString(7),
                Tags = tags[r.GetString(0)].ToList(),
                Avatars = avatars[r.GetString(0)].ToList(),
                AvatarName = self.GetValueOrDefault(id),
            },
            Enum.Parse<StorageMode>(r.GetString(5)), r.IsDBNull(6) ? null : r.GetString(6),
            DateTime.Parse(r.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), r.GetInt32(9));
        });
    }

    // ---- 書き込み

    public void AddCategory(string name)
    {
        using var transaction = _db.BeginTransaction();
        InsertCategory(name.Trim(), transaction);
        transaction.Commit();
    }

    /// <summary>渡したカテゴリだけを、今ある位置の中で並べ替える。渡さなかったカテゴリの位置は変わらない。</summary>
    public void SetCategoryOrder(IReadOnlyList<string> names)
    {
        var positions = Read("SELECT name, sort_order FROM categories ORDER BY sort_order", r => (Name: r.GetString(0), Order: r.GetInt32(1)))
            .Where(c => names.Contains(c.Name)).Select(c => c.Order).ToList();
        using var transaction = _db.BeginTransaction();
        foreach (var (name, order) in names.Zip(positions))
            Command("UPDATE categories SET sort_order = $order WHERE name = $name", transaction, ("$order", order), ("$name", name)).ExecuteNonQuery();
        transaction.Commit();
    }

    public void PinCategory(string name, bool pinned) =>
        Command("UPDATE categories SET pinned = $pinned WHERE name = $name", null, ("$pinned", pinned), ("$name", name)).ExecuteNonQuery();

    // 対応アバターとアセットのpinnedには、ピン止めした中での順番を1から入れる（0はピン止めなし）。形式を変えずに済み、前の版でも開ける
    public void PinAvatar(string name, bool pinned) =>
        Command("UPDATE avatars SET pinned = CASE WHEN $pinned THEN (SELECT MAX(pinned) + 1 FROM avatars) ELSE 0 END WHERE name = $name", null, ("$pinned", pinned), ("$name", name)).ExecuteNonQuery();

    /// <summary>ピン止めした対応アバターを、渡した順番にする。</summary>
    public void SetPinnedAvatarOrder(IReadOnlyList<string> names)
    {
        using var transaction = _db.BeginTransaction();
        foreach (var (index, name) in names.Index())
            Command("UPDATE avatars SET pinned = $order WHERE name = $name AND pinned > 0", transaction, ("$order", index + 1), ("$name", name)).ExecuteNonQuery();
        transaction.Commit();
    }

    public void PinAsset(Guid id, bool pinned) =>
        Command("UPDATE assets SET pinned = CASE WHEN $pinned THEN (SELECT MAX(pinned) + 1 FROM assets) ELSE 0 END WHERE id = $id", null, ("$pinned", pinned), ("$id", id.ToString())).ExecuteNonQuery();

    /// <summary>ピン止めしたアセットを、渡した順番にする。</summary>
    public void SetPinnedAssetOrder(IReadOnlyList<Guid> ids)
    {
        using var transaction = _db.BeginTransaction();
        foreach (var (index, id) in ids.Index())
            Command("UPDATE assets SET pinned = $order WHERE id = $id AND pinned > 0", transaction, ("$order", index + 1), ("$id", id.ToString())).ExecuteNonQuery();
        transaction.Commit();
    }

    public void RenameCategory(string name, string newName)
    {
        newName = newName.Trim();
        CheckCategoryChange(name);
        CheckName(newName);
        if (GetCategories().Contains(newName)) throw new LibraryException($"カテゴリ「{newName}」はすでにあります。統合するには、「{name}」を削除して、移動先に「{newName}」を選んでください。");

        using var transaction = _db.BeginTransaction();
        Command("INSERT INTO categories (name, sort_order, color, pinned) SELECT $new, sort_order, color, pinned AND $canPin FROM categories WHERE name = $name", transaction, ("$new", newName), ("$canPin", CanPinCategory(newName)), ("$name", name)).ExecuteNonQuery();
        MoveAndDeleteCategory(name, newName, transaction);
        transaction.Commit();
    }

    /// <param name="moveTo">入っているアセットの移動先。空のカテゴリならnullでよい。</param>
    public void DeleteCategory(string name, string? moveTo)
    {
        CheckCategoryChange(name);
        if (moveTo == name || moveTo == AvatarCategory) throw new LibraryException("別の移動先を選んでください。");
        if (moveTo is null && GetAssets().Any(a => a.Info.Category == name)) throw new LibraryException("このカテゴリに登録されているアセットの移動先を選択してください。");

        using var transaction = _db.BeginTransaction();
        MoveAndDeleteCategory(name, moveTo, transaction);
        transaction.Commit();
    }

    private static void CheckCategoryChange(string name)
    {
        if (name == AvatarCategory) throw new LibraryException($"カテゴリ「{AvatarCategory}」は変更できません。");
    }

    private void MoveAndDeleteCategory(string name, string? moveTo, SqliteTransaction transaction)
    {
        if (moveTo is not null) Command("UPDATE assets SET category = $to WHERE category = $name", transaction, ("$to", moveTo), ("$name", name)).ExecuteNonQuery();
        Command("DELETE FROM categories WHERE name = $name", transaction, ("$name", name)).ExecuteNonQuery();
    }

    /// <summary>改名する。同じ名前のアバターが別にあれば、対応する衣装と本体を引き継いで1つにまとめる。</summary>
    public void RenameAvatar(Guid id, string newName)
    {
        newName = newName.Trim();
        CheckName(newName);

        using var transaction = _db.BeginTransaction();
        (string, object?)[] parameters = [("$id", id.ToString()), ("$name", newName)];
        if (Convert.ToInt32(Command("SELECT COUNT(*) FROM avatars WHERE asset_id IS NOT NULL AND (id = $id OR name = $name)", transaction, parameters).ExecuteScalar(), CultureInfo.InvariantCulture) > 1)
            throw new LibraryException($"「{newName}」には別のアバター本体が登録されているため、まとめられません。");

        Command("""
            INSERT OR IGNORE INTO asset_avatars
                SELECT x.asset_id, $id FROM asset_avatars x JOIN avatars a ON a.id = x.avatar_id WHERE a.name = $name AND a.id <> $id;
            UPDATE avatars SET asset_id = COALESCE(asset_id, (SELECT asset_id FROM avatars WHERE name = $name AND id <> $id)),
                pinned = CASE WHEN pinned > 0 THEN pinned ELSE COALESCE((SELECT pinned FROM avatars WHERE name = $name AND id <> $id), 0) END WHERE id = $id;
            DELETE FROM avatars WHERE name = $name AND id <> $id;
            UPDATE avatars SET name = $name WHERE id = $id;
            """, transaction, parameters).ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>名前だけのアバターを消す。衣装の登録は残り、対応アバターから外れる。</summary>
    public void DeleteAvatar(Guid id)
    {
        if (GetAvatars().Any(a => a.Id == id && a.AssetId is not null)) throw new LibraryException("アバター本体が登録されているため、削除できません。先に本体のアセットを削除してください。");
        Command("DELETE FROM avatars WHERE id = $id", null, ("$id", id.ToString())).ExecuteNonQuery();
    }

    /// <summary>登録する。まだないカテゴリなら、一緒に追加する。</summary>
    public void Add(Asset asset)
    {
        using var transaction = _db.BeginTransaction();
        InsertCategory(asset.Info.Category, transaction);
        Command("""
            INSERT INTO assets (id, title, shop, category, booth_id, storage_mode, reference_path, memo, created_at, pinned)
            VALUES ($id, $title, $shop, $category, $booth, $mode, $path, $memo, $created, $pinned)
            """, transaction, [.. InfoParameters(asset.Id, asset.Info), ("$mode", asset.Storage.ToString()), ("$path", asset.ReferencePath), ("$created", asset.CreatedAt.ToString("O", CultureInfo.InvariantCulture)), ("$pinned", asset.PinOrder)]).ExecuteNonQuery();
        WriteRelations(asset.Id, asset.Info, transaction);
        transaction.Commit();
    }

    public void Update(Guid id, AssetInfo info)
    {
        using var transaction = _db.BeginTransaction();
        InsertCategory(info.Category, transaction);
        Command("UPDATE assets SET title = $title, shop = $shop, category = $category, booth_id = $booth, memo = $memo WHERE id = $id", transaction, InfoParameters(id, info)).ExecuteNonQuery();
        Command("DELETE FROM asset_tags WHERE asset_id = $id; DELETE FROM asset_avatars WHERE asset_id = $id", transaction, ("$id", id.ToString())).ExecuteNonQuery();
        WriteRelations(id, info, transaction);
        transaction.Commit();
    }

    public void SetReferencePath(Guid id, string path) =>
        Command("UPDATE assets SET reference_path = $path WHERE id = $id", null, ("$path", path), ("$id", id.ToString())).ExecuteNonQuery();

    /// <summary>登録だけを消す。アバターだった場合、名前は残るので衣装側の対応アバターは失われない。</summary>
    public void Delete(Guid id) =>
        Command("DELETE FROM assets WHERE id = $id", null, ("$id", id.ToString())).ExecuteNonQuery();

    private void WriteRelations(Guid id, AssetInfo info, SqliteTransaction transaction)
    {
        foreach (var tag in info.Tags)
            Command("INSERT OR IGNORE INTO asset_tags VALUES ($id, $tag)", transaction, ("$id", id.ToString()), ("$tag", tag)).ExecuteNonQuery();

        foreach (var name in info.Avatars)
        {
            EnsureAvatar(name, transaction);
            Command("INSERT OR IGNORE INTO asset_avatars SELECT $id, id FROM avatars WHERE name = $name", transaction, ("$id", id.ToString()), ("$name", name)).ExecuteNonQuery();
        }

        WriteOwnAvatar(id, info.AvatarName, transaction);
    }

    private void WriteOwnAvatar(Guid id, string? name, SqliteTransaction transaction)
    {
        (string, object?) idParameter = ("$id", id.ToString());
        if (name is null)
        {
            Command("UPDATE avatars SET asset_id = NULL WHERE asset_id = $id", transaction, idParameter).ExecuteNonQuery();
            return;
        }

        CheckName(name);
        // 同じ名前が既にあればそれと結び付け、なければ今の名前を変える。改名は紐付く衣装すべてに反映される
        var existing = Command("SELECT asset_id FROM avatars WHERE name = $name", transaction, ("$name", name)).ExecuteScalar();
        if (existing is string owner && owner != id.ToString()) throw new LibraryException($"アバター「{name}」は、すでに別のアセットとして登録されています。");

        if (existing is null && Command("UPDATE avatars SET name = $name WHERE asset_id = $id", transaction, idParameter, ("$name", name)).ExecuteNonQuery() > 0) return;

        EnsureAvatar(name, transaction);
        // 改名先が既にある場合は、今のアバターを選んでいる衣装とピン止めも改名先へ移してから1つにまとめる
        Command("""
            INSERT OR IGNORE INTO asset_avatars
                SELECT x.asset_id, target.id FROM asset_avatars x
                JOIN avatars own ON own.id = x.avatar_id AND own.asset_id = $id AND own.name <> $name
                JOIN avatars target ON target.name = $name;
            UPDATE avatars SET pinned = COALESCE(NULLIF((SELECT pinned FROM avatars WHERE asset_id = $id AND name <> $name), 0), pinned) WHERE name = $name;
            DELETE FROM avatars WHERE asset_id = $id AND name <> $name COLLATE NOCASE;
            """, transaction, idParameter, ("$name", name)).ExecuteNonQuery();
        Command("UPDATE avatars SET asset_id = $id, name = $name WHERE name = $name", transaction, idParameter, ("$name", name)).ExecuteNonQuery();
    }

    private void EnsureAvatar(string name, SqliteTransaction transaction)
    {
        CheckName(name);
        Command("INSERT OR IGNORE INTO avatars (id, name) VALUES ($avatar, $name)", transaction, ("$avatar", Guid.NewGuid().ToString()), ("$name", name)).ExecuteNonQuery();
    }

    private void InsertCategory(string name, SqliteTransaction transaction)
    {
        CheckName(name);
        Command("INSERT OR IGNORE INTO categories (name, sort_order, color) SELECT $name, COALESCE(MAX(sort_order), 0) + 1, COALESCE(MAX(color), -1) + 1 FROM categories", transaction, ("$name", name)).ExecuteNonQuery();
    }

    private static (string, object?)[] InfoParameters(Guid id, AssetInfo info) =>
        [("$id", id.ToString()), ("$title", info.Title), ("$shop", info.Shop), ("$category", info.Category), ("$booth", info.BoothId), ("$memo", info.Memo)];

    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null, params (string Name, object? Value)[] parameters)
    {
        var command = _db.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> convert)
    {
        using var command = Command(sql);
        using var reader = command.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) list.Add(convert(reader));
        return list;
    }
}
