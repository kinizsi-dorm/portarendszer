using Dapper;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Data;

internal static class Sql
{
    public const int PageSize = 50;

    /// <summary>LIKE pattern "%q%" with wildcards escaped (use with ESCAPE '\').</summary>
    public static string Like(string q) =>
        "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, string sql, object p) =>
        c.ExecuteScalar<long>(sql + "; SELECT last_insert_rowid();", p, tx);
}

public static class ControllerRepo
{
    private const string Select = "SELECT id, address, name, apb, enabled, download_pending FROM controllers";

    public static List<ControllerRow> All(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<ControllerRow>(Select + " ORDER BY id", transaction: tx).AsList();

    public static ControllerRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<ControllerRow>(Select + " WHERE id = @id", new { id }, tx);

    public static int SetEnabled(SqliteConnection c, SqliteTransaction? tx, long id, bool enabled) =>
        c.Execute("UPDATE controllers SET enabled = @e WHERE id = @id", new { e = enabled ? 1 : 0, id }, tx);

    /// <summary>download_pending = 1 for every enabled controller.</summary>
    public static int SetPendingForEnabled(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Execute("UPDATE controllers SET download_pending = 1 WHERE enabled = 1", transaction: tx);

    public static int SetPending(SqliteConnection c, SqliteTransaction? tx, long id, bool pending) =>
        c.Execute("UPDATE controllers SET download_pending = @p WHERE id = @id", new { p = pending ? 1 : 0, id }, tx);

    public static bool PendingExists(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.ExecuteScalar<long>("SELECT EXISTS (SELECT 1 FROM controllers WHERE download_pending = 1)", transaction: tx) == 1;
}

public static class ReaderRepo
{
    private const string Select =
        "SELECT r.id, r.controller_id, ct.address AS controller_address, r.number, r.name, r.gate, r.direction " +
        "FROM readers r JOIN controllers ct ON ct.id = r.controller_id";

    public static List<ReaderRow> All(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<ReaderRow>(Select + " ORDER BY r.id", transaction: tx).AsList();

    public static ReaderRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<ReaderRow>(Select + " WHERE r.id = @id", new { id }, tx);

    public static ReaderRow? ByAddress(SqliteConnection c, SqliteTransaction? tx, int address, int number) =>
        c.QuerySingleOrDefault<ReaderRow>(Select + " WHERE ct.address = @address AND r.number = @number", new { address, number }, tx);
}

public static class AccessRepo
{
    /// <summary>Group number of an access level on a controller (controllers.id), or null.</summary>
    public static int? GroupNo(SqliteConnection c, SqliteTransaction? tx, string access, long controllerId) =>
        c.ExecuteScalar<int?>("SELECT group_no FROM access_groups WHERE access = @access AND controller_id = @controllerId",
            new { access, controllerId }, tx);
}

public static class RoomRepo
{
    public static List<string> Names(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<string>("SELECT name FROM rooms ORDER BY id", transaction: tx).AsList();

    public static bool Exists(SqliteConnection c, SqliteTransaction? tx, string name) =>
        c.ExecuteScalar<long>("SELECT EXISTS (SELECT 1 FROM rooms WHERE name = @name)", new { name }, tx) == 1;

    /// <summary>Case-insensitive (Unicode, ordinal) match of the trimmed name; returns the stored name or null.</summary>
    public static string? Find(SqliteConnection c, SqliteTransaction? tx, string name)
    {
        var t = name.Trim();
        return c.Query<string>("SELECT name FROM rooms ORDER BY id", transaction: tx)
            .FirstOrDefault(n => string.Equals(n, t, StringComparison.OrdinalIgnoreCase));
    }
}

public static class CardRepo
{
    private const string Select =
        "SELECT c.id, c.code, c.number, c.type, c.access, (SELECT r.id FROM residents r WHERE r.card_id = c.id) AS resident_id FROM cards c";

    public static Paged<CardRow> List(SqliteConnection c, SqliteTransaction? tx, string? q, int page)
    {
        var like = string.IsNullOrWhiteSpace(q) ? null : Sql.Like(q);
        var where = like == null ? "" : " WHERE (c.code LIKE @like ESCAPE '\\' OR CAST(c.number AS TEXT) LIKE @like ESCAPE '\\')";
        var p = new { like, take = Sql.PageSize, skip = (Math.Max(page, 1) - 1) * Sql.PageSize };
        return new Paged<CardRow>
        {
            Total = c.ExecuteScalar<long>("SELECT COUNT(*) FROM cards c" + where, p, tx),
            Rows = c.Query<CardRow>(Select + where + " ORDER BY c.code, c.id LIMIT @take OFFSET @skip", p, tx).AsList(),
        };
    }

    public static CardRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<CardRow>(Select + " WHERE c.id = @id", new { id }, tx);

    public static CardRow? ByNumber(SqliteConnection c, SqliteTransaction? tx, int number) =>
        c.QuerySingleOrDefault<CardRow>(Select + " WHERE c.number = @number", new { number }, tx);

    public static CardRow? ByCode(SqliteConnection c, SqliteTransaction? tx, string code) =>
        c.QuerySingleOrDefault<CardRow>(Select + " WHERE c.code = @code", new { code }, tx);

    public static long Count(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.ExecuteScalar<long>("SELECT COUNT(*) FROM cards", transaction: tx);

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, string code, int number, string type, string access) =>
        Sql.Insert(c, tx, "INSERT INTO cards (code, number, type, access) VALUES (@code, @number, @type, @access)",
            new { code, number, type, access });

    public static int Update(SqliteConnection c, SqliteTransaction? tx, long id, string code, int number, string type, string access) =>
        c.Execute("UPDATE cards SET code = @code, number = @number, type = @type, access = @access WHERE id = @id",
            new { id, code, number, type, access }, tx);

    public static int Delete(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.Execute("DELETE FROM cards WHERE id = @id", new { id }, tx);

    /// <summary>TEMPORARY cards without an open visit (v_free_cards).</summary>
    public static List<FreeCardRow> Free(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<FreeCardRow>("SELECT id, code, number FROM v_free_cards", transaction: tx).AsList();

    /// <summary>PERMANENT cards no resident holds.</summary>
    public static List<FreeCardRow> FreePermanent(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<FreeCardRow>(
            "SELECT c.id, c.code, c.number FROM cards c WHERE c.type = 'PERMANENT' " +
            "AND NOT EXISTS (SELECT 1 FROM residents r WHERE r.card_id = c.id) ORDER BY c.code, c.number", transaction: tx).AsList();

    /// <summary>Name of the resident holding the card, else of the open visit on it, else null.</summary>
    public static string? HolderName(SqliteConnection c, SqliteTransaction? tx, long cardId) =>
        c.ExecuteScalar<string?>(
            "SELECT COALESCE((SELECT name FROM residents WHERE card_id = @cardId), " +
            "(SELECT name FROM visits WHERE card_id = @cardId AND out_at IS NULL ORDER BY id DESC LIMIT 1))",
            new { cardId }, tx);

    public static List<CardRecordRow> Records(SqliteConnection c, SqliteTransaction? tx, int controllerAddress) =>
        c.Query<CardRecordRow>("SELECT number, ctrl, group_no, flags, expiry FROM v_card_records WHERE ctrl = @controllerAddress ORDER BY number",
            new { controllerAddress }, tx).AsList();
}

public static class ResidentRepo
{
    private const string Select =
        "SELECT r.id, r.name, r.room, r.card_id, c.code AS card_code, COALESCE(v.n, 0) AS visits_30d, " +
        "COALESCE(o.d, 0) AS open_day, COALESCE(o.n, 0) AS open_night, " +
        "r.ban_until, r.ban_note, (r.photo IS NOT NULL) AS has_photo, r.note " +
        "FROM residents r LEFT JOIN cards c ON c.id = r.card_id " +
        "LEFT JOIN (SELECT host_id, COUNT(*) AS n FROM visits WHERE category = 'VISITOR' AND host_id IS NOT NULL " +
        "AND arrival >= datetime('now','localtime','-30 days') GROUP BY host_id) v ON v.host_id = r.id " +
        "LEFT JOIN (SELECT host_id, SUM(visit_type = 'DAY') AS d, SUM(visit_type = 'NIGHT') AS n FROM visits " +
        "WHERE category = 'VISITOR' AND host_id IS NOT NULL AND out_at IS NULL GROUP BY host_id) o ON o.host_id = r.id";

    /// <summary>All residents sorted by name (Note included; omitted from JSON when null).</summary>
    public static List<ResidentRow> List(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<ResidentRow>(Select + " ORDER BY r.name COLLATE NOCASE, r.id", transaction: tx).AsList();

    public static ResidentRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<ResidentRow>(Select + " WHERE r.id = @id", new { id }, tx);

    public static ResidentRow? ByCardId(SqliteConnection c, SqliteTransaction? tx, long cardId) =>
        c.QuerySingleOrDefault<ResidentRow>(Select + " WHERE r.card_id = @cardId", new { cardId }, tx);

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, string name, string room, long? cardId, string? note) =>
        Sql.Insert(c, tx, "INSERT INTO residents (name, room, card_id, note) VALUES (@name, @room, @cardId, @note)",
            new { name, room, cardId, note });

    /// <summary>Updates name, room, card and note only; the ban and the photo are not touched.</summary>
    public static int Update(SqliteConnection c, SqliteTransaction? tx, long id, string name, string room, long? cardId, string? note) =>
        c.Execute("UPDATE residents SET name = @name, room = @room, card_id = @cardId, note = @note WHERE id = @id",
            new { id, name, room, cardId, note }, tx);

    public static int Delete(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.Execute("DELETE FROM residents WHERE id = @id", new { id }, tx);

    public static int SetBan(SqliteConnection c, SqliteTransaction? tx, long id, string? until, string? note) =>
        c.Execute("UPDATE residents SET ban_until = @until, ban_note = @note WHERE id = @id", new { id, until, note }, tx);

    public static byte[]? GetPhoto(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.ExecuteScalar<byte[]?>("SELECT photo FROM residents WHERE id = @id", new { id }, tx);

    public static int SetPhoto(SqliteConnection c, SqliteTransaction? tx, long id, byte[] jpeg) =>
        c.Execute("UPDATE residents SET photo = @jpeg WHERE id = @id", new { id, jpeg }, tx);

    public static int ClearPhoto(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.Execute("UPDATE residents SET photo = NULL WHERE id = @id", new { id }, tx);
}

public static class VisitRepo
{
    private const string Cols =
        "v.id, v.category, v.card_id, c.code AS card_code, v.name, v.host_id, h.name AS host_name, h.room AS host_room, " +
        "v.visit_type, substr(v.arrival,1,16) AS arrival, substr(v.departure,1,16) AS departure, v.note";

    private const string From =
        " FROM visits v LEFT JOIN cards c ON c.id = v.card_id LEFT JOIN residents h ON h.id = v.host_id";

    private const string AdminCols = Cols +
        ", ib.name AS in_by_name, substr(v.out_at,1,16) AS out_at, ob.name AS out_by_name";

    private const string AdminFrom = From +
        " LEFT JOIN users ib ON ib.id = v.in_by LEFT JOIN users ob ON ob.id = v.out_by";

    public static List<VisitRow> Open(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<VisitRow>("SELECT " + Cols + From + " WHERE v.out_at IS NULL ORDER BY v.arrival DESC, v.id DESC", transaction: tx).AsList();

    /// <param name="from">'YYYY-MM-DD' inclusive</param>
    /// <param name="to">'YYYY-MM-DD' inclusive</param>
    public static Paged<VisitAdminRow> List(SqliteConnection c, SqliteTransaction? tx, string? from, string? to,
        string? category, bool openOnly, string? q, int page)
    {
        var where = new List<string>();
        if (!string.IsNullOrEmpty(from)) where.Add("v.arrival >= @from");
        if (!string.IsNullOrEmpty(to)) where.Add("v.arrival < date(@to, '+1 day')");
        if (!string.IsNullOrEmpty(category)) where.Add("v.category = @category");
        if (openOnly) where.Add("v.out_at IS NULL");
        var like = string.IsNullOrWhiteSpace(q) ? null : Sql.Like(q);
        if (like != null)
            where.Add("(v.name LIKE @like ESCAPE '\\' OR h.name LIKE @like ESCAPE '\\' OR c.code LIKE @like ESCAPE '\\')");
        var w = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
        var p = new { from, to, category, like, take = Sql.PageSize, skip = (Math.Max(page, 1) - 1) * Sql.PageSize };
        return new Paged<VisitAdminRow>
        {
            Total = c.ExecuteScalar<long>("SELECT COUNT(*)" + From + w, p, tx),
            Rows = c.Query<VisitAdminRow>("SELECT " + AdminCols + AdminFrom + w +
                " ORDER BY v.arrival DESC, v.id DESC LIMIT @take OFFSET @skip", p, tx).AsList(),
        };
    }

    public static VisitAdminRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<VisitAdminRow>("SELECT " + AdminCols + AdminFrom + " WHERE v.id = @id", new { id }, tx);

    public static VisitRow? OpenByCard(SqliteConnection c, SqliteTransaction? tx, long cardId) =>
        c.QueryFirstOrDefault<VisitRow>("SELECT " + Cols + From + " WHERE v.card_id = @cardId AND v.out_at IS NULL ORDER BY v.id DESC", new { cardId }, tx);

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, NewVisit v) =>
        Sql.Insert(c, tx,
            "INSERT INTO visits (category, card_id, name, host_id, visit_type, arrival, departure, note, in_by) " +
            "VALUES (@Category, @CardId, @Name, @HostId, @VisitType, @Arrival, @Departure, @Note, @InBy)", v);

    /// <summary>Sets out_at and out_by of an open visit; returns 0 when it is already closed.</summary>
    public static int Checkout(SqliteConnection c, SqliteTransaction? tx, long id, string outAt, long? outBy) =>
        c.Execute("UPDATE visits SET out_at = @outAt, out_by = @outBy WHERE id = @id AND out_at IS NULL", new { id, outAt, outBy }, tx);
}

public static class EventRepo
{
    private const string Select =
        "SELECT e.id, e.time, rd.id AS reader_id, rd.name AS reader_name, e.ctrl, e.reader, e.code, e.card_number, e.card_code, e.name " +
        "FROM events e LEFT JOIN controllers ct ON ct.address = e.ctrl " +
        "LEFT JOIN readers rd ON rd.controller_id = ct.id AND rd.number = e.reader";

    /// <summary>INSERT OR IGNORE; returns the new id, or null when the unique key dropped it.</summary>
    public static long? InsertIgnore(SqliteConnection c, SqliteTransaction? tx, NewEvent e) =>
        c.ExecuteScalar<long?>(
            "INSERT OR IGNORE INTO events (time, ctrl, reader, code, card_number, card_id, resident_id, visit_id, card_code, name) " +
            "VALUES (@Time, @Ctrl, @Reader, @Code, @CardNumber, @CardId, @ResidentId, @VisitId, @CardCode, @Name); " +
            "SELECT CASE WHEN changes() > 0 THEN last_insert_rowid() END;", e, tx);

    /// <summary>The newest 50 events, newest first.</summary>
    public static List<EventRow> Recent(SqliteConnection c, SqliteTransaction? tx = null, int limit = 50) =>
        c.Query<EventRow>(Select + " ORDER BY e.time DESC, e.id DESC LIMIT @limit", new { limit }, tx).AsList();

    public static EventRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<EventRow>(Select + " WHERE e.id = @id", new { id }, tx);

    public static InsideCounts Inside(SqliteConnection c, SqliteTransaction? tx = null)
    {
        var r = new InsideCounts();
        foreach (var (gate, inside) in c.Query<(string gate, int inside)>("SELECT gate, inside FROM v_inside_counts", transaction: tx))
        {
            if (gate == "F") r.F = inside;
            else if (gate == "L") r.L = inside;
        }
        return r;
    }
}

public static class UserRepo
{
    private const string Select = "SELECT id, username, name, password_hash, role, lang, active FROM users";

    public static List<UserRow> All(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<UserRow>(Select + " ORDER BY username COLLATE NOCASE", transaction: tx).AsList();

    public static UserRow? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.QuerySingleOrDefault<UserRow>(Select + " WHERE id = @id", new { id }, tx);

    public static UserRow? ByUsername(SqliteConnection c, SqliteTransaction? tx, string username) =>
        c.QuerySingleOrDefault<UserRow>(Select + " WHERE username = @username COLLATE NOCASE", new { username }, tx);

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, string username, string name, string role, string passwordHash, string lang = "en") =>
        Sql.Insert(c, tx, "INSERT INTO users (username, name, password_hash, role, lang) VALUES (@username, @name, @passwordHash, @role, @lang)",
            new { username, name, passwordHash, role, lang });

    public static int Update(SqliteConnection c, SqliteTransaction? tx, long id, string name, string role, bool active) =>
        c.Execute("UPDATE users SET name = @name, role = @role, active = @a WHERE id = @id", new { id, name, role, a = active ? 1 : 0 }, tx);

    public static int SetPassword(SqliteConnection c, SqliteTransaction? tx, long id, string passwordHash) =>
        c.Execute("UPDATE users SET password_hash = @passwordHash WHERE id = @id", new { id, passwordHash }, tx);

    public static int SetLang(SqliteConnection c, SqliteTransaction? tx, long id, string lang) =>
        c.Execute("UPDATE users SET lang = @lang WHERE id = @id", new { id, lang }, tx);

    public static long CountActiveAdmins(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.ExecuteScalar<long>("SELECT COUNT(*) FROM users WHERE role = 'ADMIN' AND active = 1", transaction: tx);
}

public static class AuditRepo
{
    public static long Insert(SqliteConnection c, SqliteTransaction? tx, AuditEntry a) =>
        Sql.Insert(c, tx,
            "INSERT INTO audit (time, user_id, user_name, action, card_code, card_number, person, place, details, ok) " +
            "VALUES (@time, @UserId, @UserName, @Action, @CardCode, @CardNumber, @Person, @Place, @Details, @ok)",
            new { time = Clock.Now(), a.UserId, a.UserName, a.Action, a.CardCode, a.CardNumber, a.Person, a.Place, a.Details, ok = a.Ok ? 1 : 0 });

    /// <param name="from">'YYYY-MM-DD' inclusive</param>
    /// <param name="to">'YYYY-MM-DD' inclusive</param>
    /// <param name="source">'event' or 'audit'</param>
    public static Paged<LogRow> Log(SqliteConnection c, SqliteTransaction? tx, string? from, string? to,
        string? source, string? action, string? q, int page)
    {
        var where = new List<string>();
        if (!string.IsNullOrEmpty(from)) where.Add("time >= @fromTime");
        if (!string.IsNullOrEmpty(to)) where.Add("time <= @toTime");
        if (!string.IsNullOrEmpty(source)) where.Add("source = @source");
        if (!string.IsNullOrEmpty(action)) where.Add("action = @action");
        var like = string.IsNullOrWhiteSpace(q) ? null : Sql.Like(q);
        if (like != null)
            where.Add("(person LIKE @like ESCAPE '\\' OR card_code LIKE @like ESCAPE '\\' OR CAST(card_number AS TEXT) LIKE @like ESCAPE '\\' " +
                      "OR user_name LIKE @like ESCAPE '\\' OR place LIKE @like ESCAPE '\\')");
        var w = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
        var p = new
        {
            fromTime = from + " 00:00:00", toTime = to + " 23:59:59", source, action, like,
            take = Sql.PageSize, skip = (Math.Max(page, 1) - 1) * Sql.PageSize,
        };
        return new Paged<LogRow>
        {
            Total = c.ExecuteScalar<long>("SELECT COUNT(*) FROM v_log" + w, p, tx),
            Rows = c.Query<LogRow>("SELECT source, time, user_name, action, card_code, card_number, person, place, details, ok FROM v_log" + w +
                " ORDER BY time DESC LIMIT @take OFFSET @skip", p, tx).AsList(),
        };
    }
}

public static class SettingRepo
{
    public static Dictionary<string, string> All(SqliteConnection c, SqliteTransaction? tx = null) =>
        c.Query<(string key, string value)>("SELECT key, value FROM settings", transaction: tx).ToDictionary(x => x.key, x => x.value);

    public static string? Get(SqliteConnection c, SqliteTransaction? tx, string key) =>
        c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = @key", new { key }, tx);

    public static void Set(SqliteConnection c, SqliteTransaction? tx, string key, string value) =>
        c.Execute("INSERT INTO settings (key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            new { key, value }, tx);
}
