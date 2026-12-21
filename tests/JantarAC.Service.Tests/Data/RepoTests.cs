using System.Text.Json;
using Dapper;
using JantarAC.Service.Data;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Data;

public class RepoTests
{
    private static long Card(SqliteConnection c, string code, int number, string type, string access = "ALL") =>
        CardRepo.Insert(c, null, code, number, type, access);

    private static long Resident(SqliteConnection c, string name, long? cardId = null, string room = "F101")
    {
        c.Execute("INSERT OR IGNORE INTO rooms (name) VALUES (@room)", new { room });
        return ResidentRepo.Insert(c, null, name, room, cardId, null);
    }

    private static NewEvent Ev(string time, int ctrl, int reader, int code, int card) =>
        new() { Time = time, Ctrl = ctrl, Reader = reader, Code = code, CardNumber = card };

    [Fact]
    public void Card_records_per_controller()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var perm = Card(c, "0001", 100, "PERMANENT");
        Resident(c, "Res", perm);
        Card(c, "0002", 200, "PERMANENT", "F_ONLY");
        Card(c, "0003", 300, "TEMPORARY"); // free
        var tmp = Card(c, "0004", 400, "TEMPORARY");
        var host = Resident(c, "Host");
        VisitRepo.Insert(c, null, new NewVisit { Category = "VISITOR", CardId = tmp, Name = "V", HostId = host, VisitType = "DAY",
            Arrival = "2026-01-01 10:00:00", Departure = "2026-01-05 12:00:00" });
        var noEnd = Card(c, "0005", 500, "TEMPORARY", "F_ONLY");
        VisitRepo.Insert(c, null, new NewVisit { Category = "WORKER", CardId = noEnd, Name = "W", Arrival = "2026-01-01 10:00:00" });

        // (group, flags, expiry) per controller 1,2,3
        void Check(int number, (int, int, string?)[] expected)
        {
            for (var ctrl = 1; ctrl <= 3; ctrl++)
            {
                var r = CardRepo.Records(c, null, ctrl).Single(x => x.Number == number);
                Assert.Equal(expected[ctrl - 1], (r.GroupNo, r.Flags, r.Expiry));
            }
        }
        Check(100, new (int, int, string?)[] { (1, 0, null), (1, 0, null), (1, 0, null) });
        Check(200, new (int, int, string?)[] { (1, 0, null), (2, 0, null), (1, 0, null) });
        Check(300, new (int, int, string?)[] { (2, 0, null), (2, 0, null), (2, 0, null) });
        Check(400, new (int, int, string?)[] { (1, 128, "2026-01-05"), (1, 128, "2026-01-05"), (1, 128, "2026-01-05") });
        Check(500, new (int, int, string?)[] { (1, 128, "2099-12-30"), (2, 128, "2099-12-30"), (1, 128, "2099-12-30") });
        Assert.Equal(new[] { 100, 200, 300, 400, 500 }, CardRepo.Records(c, null, 1).Select(x => x.Number));

        ControllerRepo.SetEnabled(c, null, 2, false);
        Assert.Empty(CardRepo.Records(c, null, 2));
        Assert.Equal(1, AccessRepo.GroupNo(c, null, "F_ONLY", 2) - 1);
    }

    [Fact]
    public void Inside_counters_scenario()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var card = Card(c, "0001", 671432, "PERMANENT");
        Resident(c, "Res", card);
        Assert.Equal((0, 0), (EventRepo.Inside(c).F, EventRepo.Inside(c).L));
        EventRepo.InsertIgnore(c, null, Ev("2026-01-01 08:00:00", 1, 1, 1, 671432)); // entry at F
        var i = EventRepo.Inside(c);
        Assert.Equal((1, 0), (i.F, i.L));
        EventRepo.InsertIgnore(c, null, Ev("2026-01-01 09:00:00", 2, 1, 2, 671432)); // exit at L
        i = EventRepo.Inside(c);
        Assert.Equal((0, 0), (i.F, i.L));
        EventRepo.InsertIgnore(c, null, Ev("2026-01-01 10:00:00", 3, 1, 1, 671432)); // key pickup
        i = EventRepo.Inside(c);
        Assert.Equal((0, 0), (i.F, i.L));
        EventRepo.InsertIgnore(c, null, Ev("2026-01-01 11:00:00", 2, 2, 1, 671432)); // entry at L
        i = EventRepo.Inside(c);
        Assert.Equal((0, 1), (i.F, i.L));
    }

    [Fact]
    public void Log_lists_events_and_audit_newest_first_with_filters()
    {
        using var t = new TestDb();
        using var c = t.Open();
        EventRepo.InsertIgnore(c, null, new NewEvent { Time = "2026-03-01 10:00:00", Ctrl = 1, Reader = 1, Code = 1, CardNumber = 55, CardCode = "0055", Name = "Anna" });
        c.Execute("INSERT INTO audit (time, action, user_name, person, place, details, ok) VALUES ('2026-03-01 11:00:00','GATE_OPEN','admin',NULL,'F gate',NULL,1)");
        c.Execute("INSERT INTO audit (time, action, user_name, ok) VALUES ('2026-03-02 09:00:00','LOGIN_FAILED','x',0)");
        EventRepo.InsertIgnore(c, null, new NewEvent { Time = "2026-02-28 23:59:59", Ctrl = 9, Reader = 7, Code = 13, CardNumber = 56 });

        var all = AuditRepo.Log(c, null, null, null, null, null, null, 1);
        Assert.Equal(4, all.Total);
        Assert.Equal(new[] { "LOGIN_FAILED", "GATE_OPEN", "EVENT_1", "EVENT_13" }, all.Rows.Select(r => r.Action));
        Assert.False(all.Rows[0].Ok);
        Assert.Equal("F gate - IN", all.Rows[2].Place);
        Assert.Equal("Controller 9 reader 7", all.Rows[3].Place);

        Assert.Equal(2, AuditRepo.Log(c, null, "2026-03-01", "2026-03-01", null, null, null, 1).Total);
        Assert.Single(AuditRepo.Log(c, null, null, null, "event", "EVENT_13", null, 1).Rows);
        Assert.Single(AuditRepo.Log(c, null, null, null, null, null, "anna", 1).Rows);
        Assert.Single(AuditRepo.Log(c, null, null, null, null, null, "55", 1).Rows, r => r.Source == "event" && r.CardCode == "0055");
        Assert.Single(AuditRepo.Log(c, null, null, null, "audit", null, "admin", 1).Rows);
        Assert.Empty(AuditRepo.Log(c, null, null, null, null, null, "%", 1).Rows);

        AuditRepo.Insert(c, null, new AuditEntry { Action = "CARD_ADD", CardCode = "0001", CardNumber = 1, Person = "P", Ok = false });
        var last = AuditRepo.Log(c, null, null, null, "audit", "CARD_ADD", null, 1).Rows.Single();
        Assert.False(last.Ok);
        Assert.Equal(Clock.Today(), last.Time[..10]);
    }

    [Fact]
    public void Event_insert_ignores_duplicates_and_recent_has_reader()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var e = new NewEvent { Time = "2026-01-01 08:00:00", Ctrl = 2, Reader = 2, Code = 1, CardNumber = 7, CardCode = "0007", Name = "N" };
        var id = EventRepo.InsertIgnore(c, null, e);
        Assert.NotNull(id);
        Assert.Null(EventRepo.InsertIgnore(c, null, e));
        Assert.Equal(1, c.ExecuteScalar<int>("SELECT COUNT(*) FROM events"));
        var row = EventRepo.Get(c, null, id!.Value)!;
        Assert.Equal(3, row.ReaderId);
        Assert.Equal("L gate - IN", row.ReaderName);
        Assert.Equal("0007", row.CardCode);
        for (var i = 0; i < 60; i++) EventRepo.InsertIgnore(c, null, Ev($"2026-02-01 08:{i:00}:00", 1, 1, 1, 9));
        var recent = EventRepo.Recent(c);
        Assert.Equal(50, recent.Count);
        Assert.Equal("2026-02-01 08:59:00", recent[0].Time);
        Assert.Equal(JsonSerializer.Serialize(new[] { "id", "time", "reader_id", "reader_name", "ctrl", "reader", "code", "card_number", "card_code", "name" }),
            JsonSerializer.Serialize(JsonProps(recent[0])));
    }

    private static string[] JsonProps(object o) =>
        JsonDocument.Parse(JsonSerializer.Serialize(o, Json)).RootElement.EnumerateObject().Select(p => p.Name).ToArray();

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Fact]
    public void Visits_30d_counts_only_visitor_rows_of_last_30_days()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var host = Resident(c, "Host");
        var other = Resident(c, "Aaa");
        string D(int days) => Clock.Format(DateTime.Now.AddDays(-days));
        void V(string cat, long h, string arrival) => VisitRepo.Insert(c, null, new NewVisit
            { Category = cat, Name = "n", HostId = cat == "VISITOR" ? h : h, VisitType = cat == "VISITOR" ? "DAY" : null, Arrival = arrival });
        V("VISITOR", host, D(1));
        V("VISITOR", host, D(29));
        V("VISITOR", host, D(31));
        V("WORKER", host, D(1));
        V("VISITOR", other, D(2));
        var list = ResidentRepo.List(c);
        Assert.Equal(new[] { "Aaa", "Host" }, list.Select(r => r.Name));
        Assert.Equal(1, list[0].Visits30d);
        Assert.Equal(2, list[1].Visits30d);
        Assert.Equal(2, ResidentRepo.Get(c, null, host)!.Visits30d);
        Assert.Contains("\"visits_30d\":2", JsonSerializer.Serialize(list[1], Json));
    }

    [Fact]
    public void Open_day_and_night_count_only_open_visitor_rows_of_the_host()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var host = Resident(c, "Host");
        var other = Resident(c, "Aaa");
        var now = Clock.Format(DateTime.Now);
        long V(string cat, long h, string? type) => VisitRepo.Insert(c, null, new NewVisit
            { Category = cat, Name = "n", HostId = h, VisitType = type, Arrival = now });
        V("VISITOR", host, "DAY");
        V("VISITOR", host, "DAY");
        var closed = V("VISITOR", host, "DAY");
        V("VISITOR", host, "NIGHT");
        V("WORKER", host, null);
        V("VISITOR", other, "NIGHT");
        c.Execute("UPDATE visits SET out_at = @now WHERE id = @closed", new { now, closed });
        var h = ResidentRepo.Get(c, null, host)!;
        Assert.Equal((2, 1), (h.OpenDay, h.OpenNight));
        var o = ResidentRepo.Get(c, null, other)!;
        Assert.Equal((0, 1), (o.OpenDay, o.OpenNight));
        Assert.Contains("\"open_day\":2,\"open_night\":1", JsonSerializer.Serialize(h, Json));
    }

    [Fact]
    public void Resident_update_keeps_ban_and_photo_and_json_shape()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var card = Card(c, "0001", 1, "PERMANENT");
        var id = Resident(c, "Old", null);
        ResidentRepo.SetBan(c, null, id, "2030-01-01", "rude");
        ResidentRepo.SetPhoto(c, null, id, new byte[] { 1, 2, 3 });
        c.Execute("INSERT OR IGNORE INTO rooms (name) VALUES ('L601')");
        ResidentRepo.Update(c, null, id, "New", "L601", card, "note");
        var r = ResidentRepo.Get(c, null, id)!;
        Assert.Equal(("New", "L601", card, "note"), (r.Name, r.Room, r.CardId, r.Note));
        Assert.Equal(("2030-01-01", "rude", true, "0001"), (r.BanUntil, r.BanNote, r.HasPhoto, r.CardCode));
        Assert.Equal(new byte[] { 1, 2, 3 }, ResidentRepo.GetPhoto(c, null, id));
        Assert.Equal(id, ResidentRepo.ByCardId(c, null, card)!.Id);
        Assert.Equal("New", CardRepo.HolderName(c, null, card));
        Assert.Equal(id, CardRepo.Get(c, null, card)!.ResidentId);
        Assert.Empty(CardRepo.FreePermanent(c));
        ResidentRepo.ClearPhoto(c, null, id);
        Assert.False(ResidentRepo.List(c).Single().HasPhoto);
        Assert.Equal(new[] { "id", "name", "room", "card_id", "card_code", "visits_30d", "open_day", "open_night", "ban_until", "ban_note", "has_photo", "note" },
            JsonProps(ResidentRepo.List(c).Single()));
        ResidentRepo.SetBan(c, null, id, null, null);
        Assert.Null(ResidentRepo.Get(c, null, id)!.BanUntil);
        // deleting a card clears the link (FK on, ON DELETE SET NULL)
        CardRepo.Delete(c, null, card);
        Assert.Null(ResidentRepo.Get(c, null, id)!.CardId);
    }

    [Fact]
    public void Cards_list_search_holder_and_free_lists()
    {
        using var t = new TestDb();
        using var c = t.Open();
        Card(c, "0002", 123456, "TEMPORARY");
        var tmp = Card(c, "0001", 999, "TEMPORARY");
        Card(c, "0003", 5, "PERMANENT");
        Assert.Equal(new[] { "0001", "0002", "0003" }, CardRepo.List(c, null, null, 1).Rows.Select(r => r.Code));
        Assert.Equal(new[] { "0002" }, CardRepo.List(c, null, "3456", 1).Rows.Select(r => r.Code));
        Assert.Equal(new[] { "0003" }, CardRepo.List(c, null, "0003", 1).Rows.Select(r => r.Code));
        Assert.Equal(1, CardRepo.List(c, null, "0003", 1).Total);
        Assert.Equal(3, CardRepo.Count(c));
        Assert.Equal(new[] { "0001", "0002" }, CardRepo.Free(c).Select(r => r.Code));
        Assert.Equal(new[] { "0003" }, CardRepo.FreePermanent(c).Select(r => r.Code));
        Assert.Equal(999, CardRepo.ByCode(c, null, "0001")!.Number);
        Assert.Equal("0001", CardRepo.ByNumber(c, null, 999)!.Code);
        Assert.Null(CardRepo.HolderName(c, null, tmp));

        var host = Resident(c, "Host");
        var vid = VisitRepo.Insert(c, null, new NewVisit { Category = "VISITOR", CardId = tmp, Name = "Visitor X", HostId = host, VisitType = "NIGHT",
            Arrival = "2026-05-01 10:00:00", Departure = "2026-05-02 10:00:00", InBy = null });
        Assert.Equal("Visitor X", CardRepo.HolderName(c, null, tmp));
        Assert.Equal(new[] { "0002" }, CardRepo.Free(c).Select(r => r.Code));
        Assert.Equal(vid, VisitRepo.OpenByCard(c, null, tmp)!.Id);
        var open = VisitRepo.Open(c).Single();
        Assert.Equal(("0001", "Host", "F101", "2026-05-01 10:00", "2026-05-02 10:00"), (open.CardCode, open.HostName, open.HostRoom, open.Arrival, open.Departure));
        Assert.Equal(1, VisitRepo.Checkout(c, null, vid, "2026-05-01 12:00:00", null));
        Assert.Equal(0, VisitRepo.Checkout(c, null, vid, "2026-05-01 13:00:00", null));
        Assert.Empty(VisitRepo.Open(c));
        Assert.Null(CardRepo.HolderName(c, null, tmp));
        Assert.Equal("2026-05-01 12:00", VisitRepo.Get(c, null, vid)!.OutAt);
    }

    [Fact]
    public void Visit_admin_list_filters()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var admin = UserRepo.Insert(c, null, "Admin", "The Admin", "ADMIN", "hash");
        var host = Resident(c, "Hostname");
        var k1 = Card(c, "0001", 1, "TEMPORARY");
        var k2 = Card(c, "0002", 2, "TEMPORARY");
        VisitRepo.Insert(c, null, new NewVisit { Category = "VISITOR", CardId = k1, Name = "Alice", HostId = host, VisitType = "DAY", Arrival = "2026-04-10 23:30:00", InBy = admin });
        var w = VisitRepo.Insert(c, null, new NewVisit { Category = "WORKER", CardId = k2, Name = "Bob_x", Arrival = "2026-04-11 00:00:00", InBy = admin });
        VisitRepo.Checkout(c, null, w, "2026-04-11 08:00:00", admin);
        List<string> N(string? from = null, string? to = null, string? cat = null, bool open = false, string? q = null) =>
            VisitRepo.List(c, null, from, to, cat, open, q, 1).Rows.Select(r => r.Name).ToList();
        Assert.Equal(new[] { "Bob_x", "Alice" }, N());
        Assert.Equal(new[] { "Alice" }, N(to: "2026-04-10"));
        Assert.Equal(new[] { "Bob_x" }, N(from: "2026-04-11"));
        Assert.Equal(new[] { "Bob_x" }, N(cat: "WORKER"));
        Assert.Equal(new[] { "Alice" }, N(open: true));
        Assert.Equal(new[] { "Alice" }, N(q: "hostn"));
        Assert.Equal(new[] { "Bob_x" }, N(q: "0002"));
        Assert.Empty(N(q: "Bob_y"));
        Assert.Equal(new[] { "Bob_x" }, N(q: "ob_x"));
        var row = VisitRepo.List(c, null, null, null, "WORKER", false, null, 1).Rows.Single();
        Assert.Equal(("The Admin", "2026-04-11 08:00", "The Admin"), (row.InByName, row.OutAt, row.OutByName));
        Assert.Equal(new[] { "id", "category", "card_id", "card_code", "name", "host_id", "host_name", "host_room", "visit_type", "arrival", "departure", "note",
            "in_by_name", "out_at", "out_by_name" }.Order(), JsonProps(row).Order());
    }

    [Fact]
    public void Users_settings_controllers_readers()
    {
        using var t = new TestDb();
        using var c = t.Open();
        var id = UserRepo.Insert(c, null, "Boss", "Boss B", "ADMIN", "h1");
        Assert.Equal(id, UserRepo.ByUsername(c, null, "BOSS")!.Id);
        Assert.Equal(1, UserRepo.CountActiveAdmins(c));
        UserRepo.Update(c, null, id, "Boss C", "PORTA", false);
        UserRepo.SetLang(c, null, id, "hu");
        UserRepo.SetPassword(c, null, id, "h2");
        var u = UserRepo.Get(c, null, id)!;
        Assert.Equal(("Boss C", "PORTA", false, "hu", "h2"), (u.Name, u.Role, u.Active, u.Lang, u.PasswordHash));
        Assert.Equal(0, UserRepo.CountActiveAdmins(c));
        Assert.Equal(new[] { "id", "username", "name", "role", "lang", "active" }, JsonProps(u));
        Assert.Single(UserRepo.All(c));

        var s = SettingRepo.All(c);
        Assert.Equal("02:30", s["backup_time"]);
        SettingRepo.Set(c, null, "log_level", "10");
        SettingRepo.Set(c, null, "new_key", "v");
        Assert.Equal("10", SettingRepo.Get(c, null, "log_level"));
        Assert.Equal("v", SettingRepo.Get(c, null, "new_key"));
        Assert.Null(SettingRepo.Get(c, null, "zzz"));

        Assert.Equal(3, ControllerRepo.All(c).Count);
        Assert.False(ControllerRepo.PendingExists(c));
        ControllerRepo.SetEnabled(c, null, 3, false);
        ControllerRepo.SetPendingForEnabled(c);
        Assert.Equal(new[] { true, true, false }, ControllerRepo.All(c).Select(x => x.DownloadPending));
        ControllerRepo.SetPending(c, null, 1, false);
        Assert.True(ControllerRepo.PendingExists(c));
        Assert.False(ControllerRepo.Get(c, null, 3)!.Enabled);
        Assert.Equal(5, ReaderRepo.All(c).Count);
        var rd = ReaderRepo.ByAddress(c, null, 2, 2)!;
        Assert.Equal((3L, "L gate - IN", "L"), (rd.Id, rd.Name, rd.Gate));
        Assert.Equal(2, ReaderRepo.Get(c, null, 3)!.ControllerAddress);
    }

    [Fact]
    public void Transactions_combine_repos()
    {
        using var t = new TestDb();
        using var c = t.Open();
        using (var tx = c.BeginTransaction())
        {
            CardRepo.Insert(c, tx, "0001", 1, "PERMANENT", "ALL");
            AuditRepo.Insert(c, tx, new AuditEntry { Action = "CARD_ADD" });
            tx.Rollback();
        }
        Assert.Equal(0, CardRepo.Count(c));
        Assert.Empty(AuditRepo.Log(c, null, null, null, "audit", null, null, 1).Rows);
    }
}
