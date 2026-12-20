using System.Net.Http.Headers;
using JantarAC.Service.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace JantarAC.Service.Tests.Web;

public class ApiTests : IDisposable
{
    private readonly TestApp _a = new();
    public void Dispose() => _a.Dispose();

    private static string Now(int addMinutes = 0) => DateTime.Now.AddMinutes(addMinutes).ToString("yyyy-MM-dd HH:mm");

    private static readonly (string Method, string Path)[] AdminRoutes =
    [
        ("GET", "/api/visits"), ("GET", "/api/rooms"), ("POST", "/api/residents"), ("PUT", "/api/residents/1"),
        ("PUT", "/api/residents/1/photo"), ("DELETE", "/api/residents/1/photo"), ("DELETE", "/api/residents/1"),
        ("GET", "/api/cards"), ("POST", "/api/cards"), ("PUT", "/api/cards/1"), ("DELETE", "/api/cards/1"),
        ("POST", "/api/enroll"), ("DELETE", "/api/enroll"),
        ("GET", "/api/controllers"), ("PUT", "/api/controllers/1/enabled"), ("POST", "/api/controllers/sync-clock"),
        ("POST", "/api/controllers/download"), ("POST", "/api/import/cards"), ("POST", "/api/import/residents"),
        ("GET", "/api/users"), ("POST", "/api/users"), ("PUT", "/api/users/1"), ("PUT", "/api/users/1/password"),
        ("GET", "/api/settings"), ("PUT", "/api/settings"), ("POST", "/api/backup"), ("GET", "/api/backups"),
        ("GET", "/api/log"),
    ];

    [Fact]
    public async Task Every_admin_endpoint_is_403_for_porta()
    {
        var porta = await _a.AsPorta();
        foreach (var (m, p) in AdminRoutes)
        {
            var r = await porta.Send(m, p, m is "GET" or "DELETE" ? null : new { });
            Assert.True(r.Code == 403, $"{m} {p} -> {r.Code}");
            Assert.Equal("error.forbidden", r.Error);
        }
    }

    [Fact]
    public void Admin_route_list_matches_the_registered_endpoints()
    {
        var eps = _a.App.Services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/")).ToList();
        string Norm(string t) => System.Text.RegularExpressions.Regex.Replace(t, @"\{[^}]*\}", "1").TrimEnd((char)47);
        var admin = new HashSet<string>();
        foreach (var e in eps)
        {
            var policies = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(x => x.Policy).ToList();
            var anon = e.Metadata.GetMetadata<IAllowAnonymous>() != null;
            if (anon) { Assert.Equal("/api/login", e.RoutePattern.RawText); continue; }
            Assert.NotEmpty(policies); // no endpoint without authorization
            if (policies.Contains(Auth.Admin))
                foreach (var m in e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)
                    admin.Add(m + " " + Norm(e.RoutePattern.RawText!));
        }
        Assert.Equal(AdminRoutes.Select(r => r.Method + " " + r.Path).OrderBy(x => x), admin.OrderBy(x => x));
    }

    // ---- check-in / check-out ----

    [Fact]
    public async Task Checkin_checkout_flow()
    {
        var host = _a.NewResident("Host Resident");
        var card = _a.NewCard("0007", 700);
        var porta = await _a.AsPorta();
        var body = new { category = "VISITOR", card_id = card, name = "Visitor One", host_id = host, visit_type = "DAY", arrival = Now(), departure = Now(60), note = "n" };
        var r = await porta.Post("/api/visits", body);
        Assert.Equal(201, r.Code);
        var id = r.Id;

        var again = await porta.Post("/api/visits", body);
        Assert.Equal(409, again.Code);
        Assert.Equal("error.card_taken", again.Error);

        var open = await porta.Get("/api/visits/open");
        var row = open.Json.EnumerateArray().Single();
        Assert.Equal("0007", row.GetProperty("card_code").GetString());
        Assert.Equal("Host Resident", row.GetProperty("host_name").GetString());
        Assert.Equal(16, row.GetProperty("arrival").GetString()!.Length);
        Assert.Empty((await porta.Get("/api/cards/free")).Json.EnumerateArray());

        Assert.Equal("in_by", "in_by");
        Assert.Equal(_a.Q<long>("SELECT id FROM users WHERE username='porta'"), _a.Q<long>("SELECT in_by FROM visits WHERE id=@id", new { id }));
        Assert.EndsWith(":00", _a.Q<string>("SELECT arrival FROM visits WHERE id=@id", new { id }));

        var admin = await _a.AsAdmin();
        Assert.Equal(204, (await admin.Post($"/api/visits/{id}/checkout")).Code);
        var second = await porta.Post($"/api/visits/{id}/checkout");
        Assert.Equal(409, second.Code);
        Assert.Equal("error.visit_closed", second.Error);
        Assert.NotNull(_a.Q<string>("SELECT out_at FROM visits WHERE id=@id", new { id }));
        Assert.Single((await porta.Get("/api/cards/free")).Json.EnumerateArray());
        Assert.Equal(404, (await porta.Post("/api/visits/9999/checkout")).Code);

        var list = await admin.Get("/api/visits?category=VISITOR&open=false&q=Visitor");
        Assert.Equal(1, list.Json.GetProperty("total").GetInt64());
        Assert.Equal("porta", _a.Q<string>("SELECT username FROM users WHERE id = (SELECT in_by FROM visits WHERE id=@id)", new { id }));
    }

    [Fact]
    public async Task Visit_validation()
    {
        var host = _a.NewResident("Host");
        var card = _a.NewCard("0008", 800);
        var perm = _a.NewCard("0009", 900, "PERMANENT");
        var porta = await _a.AsPorta();
        object V(string cat = "VISITOR", long? cardId = null, string name = "V", long? hostId = -1, string? type = "DAY", string? arrival = null, string? dep = null) =>
            new { category = cat, card_id = cardId ?? card, name, host_id = hostId == -1 ? host : hostId, visit_type = type, arrival = arrival ?? Now(), departure = dep, note = (string?)null };

        var noHost = await porta.Post("/api/visits", V(hostId: null));
        Assert.Equal(400, noHost.Code);
        Assert.Equal("error.invalid", noHost.Error);
        Assert.Equal("host_id", noHost.Detail);
        Assert.Equal("visit_type", (await porta.Post("/api/visits", V(type: null))).Detail);
        Assert.Equal("category", (await porta.Post("/api/visits", V(cat: "X"))).Detail);
        Assert.Equal("name", (await porta.Post("/api/visits", V(name: " "))).Detail);
        Assert.Equal("name", (await porta.Post("/api/visits", V(name: new string('x', 61)))).Detail);
        Assert.Equal("arrival", (await porta.Post("/api/visits", V(arrival: "2026-12-19T10:00"))).Detail);
        Assert.Equal("departure", (await porta.Post("/api/visits", V(arrival: "2026-12-19 10:00", dep: "2026-12-19 10:00"))).Detail);
        Assert.Equal("departure", (await porta.Post("/api/visits", V(arrival: "2026-12-19 10:00", dep: "2026-12-19 09:00"))).Detail);
        Assert.Equal("host_id", (await porta.Post("/api/visits", V(hostId: 9999))).Detail);
        Assert.Equal(404, (await porta.Post("/api/visits", V(cardId: 9999))).Code);
        Assert.Equal("error.card_taken", (await porta.Post("/api/visits", V(cardId: perm))).Error);
        Assert.Equal(0, _a.Q<long>("SELECT COUNT(*) FROM visits"));

        var w = await porta.Post("/api/visits", V("WORKER", hostId: host, type: "NIGHT"));
        Assert.Equal(201, w.Code);
        var row = _a.List<(long? host_id, string? visit_type, string? departure)>("SELECT host_id, visit_type, departure FROM visits").Single();
        Assert.Null(row.host_id);
        Assert.Null(row.visit_type);
        Assert.Null(row.departure);
    }

    [Fact]
    public async Task Invalid_json_is_400()
    {
        var porta = await _a.AsPorta();
        var r = await porta.Send("POST", "/api/visits", content: new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(400, r.Code);
        Assert.Equal("error.invalid", r.Error);
    }

    // ---- residents ----

    [Fact]
    public async Task Resident_crud_ban_kept_and_delete_frees_card()
    {
        var admin = await _a.AsAdmin();
        var porta = await _a.AsPorta();
        var perm = _a.NewCard("0100", 1000, "PERMANENT");
        var created = await admin.Post("/api/residents", new { name = "Anna", room = "L601", card_id = perm, note = "hello" });
        Assert.Equal(201, created.Code);
        var id = created.Id;

        var list = (await porta.Get("/api/residents")).Json.EnumerateArray().Single();
        Assert.Equal("hello", list.GetProperty("note").GetString());
        Assert.Equal("0100", list.GetProperty("card_code").GetString());
        Assert.False(list.GetProperty("has_photo").GetBoolean());

        var until = DateTime.Now.AddDays(10).ToString("yyyy-MM-dd");
        Assert.Equal(204, (await porta.Put($"/api/residents/{id}/ban", new { until, note = "noise" })).Code);
        Assert.Equal(204, (await admin.Put($"/api/residents/{id}", new { name = "Anna B", room = "F101", card_id = perm, note = "" })).Code);
        var after = (await porta.Get("/api/residents")).Json.EnumerateArray().Single();
        Assert.Equal(until, after.GetProperty("ban_until").GetString());
        Assert.Equal("noise", after.GetProperty("ban_note").GetString());
        Assert.Equal("Anna B", after.GetProperty("name").GetString());
        Assert.Equal("F101", after.GetProperty("room").GetString());

        // the card cannot go to a second resident
        var other = await admin.Post("/api/residents", new { name = "Bela", room = "F101", card_id = perm });
        Assert.Equal(409, other.Code);
        Assert.Equal("error.card_in_use", other.Error);
        Assert.Equal("Anna B", other.Detail);

        // delete frees the card; visits keep the name, host becomes empty
        var tmp = _a.NewCard("0101", 1001);
        var visit = await porta.Post("/api/visits", new { category = "VISITOR", card_id = tmp, name = "Guest", host_id = id, visit_type = "DAY", arrival = Now() });
        Assert.Equal(201, visit.Code);
        Assert.Equal(204, (await admin.Delete($"/api/residents/{id}")).Code);
        Assert.Equal(0, _a.Q<long>("SELECT COUNT(*) FROM residents"));
        Assert.Equal(1, _a.Q<long>("SELECT COUNT(*) FROM cards WHERE id=@perm", new { perm }));
        Assert.Null(_a.Q<long?>("SELECT host_id FROM visits"));
        Assert.Equal("Guest", _a.Q<string>("SELECT name FROM visits"));
        Assert.Equal(404, (await admin.Delete($"/api/residents/{id}")).Code);
        Assert.Equal(404, (await admin.Put($"/api/residents/{id}", new { name = "x", room = "F101" })).Code);
    }

    [Fact]
    public async Task Resident_validation_and_unknown_room()
    {
        var admin = await _a.AsAdmin();
        var r = await admin.Post("/api/residents", new { name = "Anna", room = "NOPE", note = "" });
        Assert.Equal(400, r.Code);
        Assert.Equal("error.invalid", r.Error);
        Assert.Equal("room", r.Detail);
        Assert.Equal("room", (await admin.Post("/api/residents", new { name = "Anna", room = "l601" })).Detail); // exact names only
        Assert.Equal("name", (await admin.Post("/api/residents", new { name = new string('x', 61), room = "L601" })).Detail);
        Assert.Equal("name", (await admin.Post("/api/residents", new { name = "", room = "L601" })).Detail);
        Assert.Equal("note", (await admin.Post("/api/residents", new { name = "A", room = "L601", note = new string('x', 201) })).Detail);
        var tmp = _a.NewCard("0200", 2000);
        Assert.Equal("card_id", (await admin.Post("/api/residents", new { name = "A", room = "L601", card_id = tmp })).Detail);
        Assert.Equal("card_id", (await admin.Post("/api/residents", new { name = "A", room = "L601", card_id = 99999 })).Detail);
        Assert.Equal(0, _a.Q<long>("SELECT COUNT(*) FROM residents"));
        Assert.Equal(201, (await admin.Post("/api/residents", new { name = new string('x', 60), room = "LMozgássérült" })).Code);
        Assert.Equal(196, (await admin.Get("/api/rooms")).Json.GetArrayLength());
    }

    [Fact]
    public async Task Ban_validation()
    {
        var porta = await _a.AsPorta();
        var id = _a.NewResident("Anna");
        var yesterday = DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd");
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var r = await porta.Put($"/api/residents/{id}/ban", new { until = yesterday, note = "x" });
        Assert.Equal(400, r.Code);
        Assert.Equal("error.invalid", r.Error);
        Assert.Equal("until", r.Detail);
        Assert.Equal("note", (await porta.Put($"/api/residents/{id}/ban", new { until = today, note = " " })).Detail);
        Assert.Equal("note", (await porta.Put($"/api/residents/{id}/ban", new { until = today, note = new string('x', 201) })).Detail);
        Assert.Equal("until", (await porta.Put($"/api/residents/{id}/ban", new { until = "soon", note = "x" })).Detail);
        Assert.Equal(204, (await porta.Put($"/api/residents/{id}/ban", new { until = today, note = "x" })).Code);
        Assert.Equal(404, (await porta.Put("/api/residents/999/ban", new { until = today, note = "x" })).Code);
    }

    [Fact]
    public async Task Photo_rules()
    {
        var admin = await _a.AsAdmin();
        var porta = await _a.AsPorta();
        var id = _a.NewResident("Anna");
        HttpContent Jpeg(byte[] b) { var c = new ByteArrayContent(b); c.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg"); return c; }
        var good = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        Assert.Equal(404, (await porta.Get($"/api/residents/{id}/photo")).Code);
        Assert.Equal("error.photo_invalid", (await admin.Send("PUT", $"/api/residents/{id}/photo", content: Jpeg([0x89, 0x50, 0x4E, 0x47]))).Error);
        Assert.Equal("error.photo_invalid", (await admin.Send("PUT", $"/api/residents/{id}/photo", content: Jpeg([]))).Error);
        var big = new byte[150 * 1024 + 1]; big[0] = 0xFF; big[1] = 0xD8;
        var tooBig = await admin.Send("PUT", $"/api/residents/{id}/photo", content: Jpeg(big));
        Assert.Equal(400, tooBig.Code);
        Assert.Equal("error.photo_invalid", tooBig.Error);
        var max = new byte[150 * 1024]; max[0] = 0xFF; max[1] = 0xD8;
        Assert.Equal(204, (await admin.Send("PUT", $"/api/residents/{id}/photo", content: Jpeg(max))).Code);
        Assert.Equal(204, (await admin.Send("PUT", $"/api/residents/{id}/photo", content: Jpeg(good))).Code);
        var got = await porta.Get($"/api/residents/{id}/photo");
        Assert.Equal(200, got.Code);
        Assert.Equal(good, got.Bytes);
        Assert.True((await porta.Get("/api/residents")).Json.EnumerateArray().Single().GetProperty("has_photo").GetBoolean());
        Assert.Equal(204, (await admin.Delete($"/api/residents/{id}/photo")).Code);
        Assert.Equal(404, (await porta.Get($"/api/residents/{id}/photo")).Code);
        Assert.Equal(404, (await admin.Send("PUT", "/api/residents/999/photo", content: Jpeg(good))).Code);
    }

    // ---- cards ----

    [Fact]
    public async Task Card_rules_and_download_pending()
    {
        var admin = await _a.AsAdmin();
        var r = await admin.Post("/api/cards", new { code = "7", number = 70, type = "TEMPORARY", access = "ALL" });
        Assert.Equal(201, r.Code);
        Assert.Equal("0007", _a.Q<string>("SELECT code FROM cards WHERE id=@id", new { id = r.Id }));
        Assert.Equal(3, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));

        Assert.Equal("error.card_exists", (await admin.Post("/api/cards", new { code = "8", number = 70, type = "TEMPORARY" })).Error);
        Assert.Equal("error.code_exists", (await admin.Post("/api/cards", new { code = "0007", number = 71, type = "TEMPORARY" })).Error);
        Assert.Equal("number", (await admin.Post("/api/cards", new { code = "9", number = 0, type = "TEMPORARY" })).Detail);
        Assert.Equal("number", (await admin.Post("/api/cards", new { code = "9", number = 16777216, type = "TEMPORARY" })).Detail);
        Assert.Equal(201, (await admin.Post("/api/cards", new { code = "9", number = 16777215, type = "TEMPORARY" })).Code);
        Assert.Equal("code", (await admin.Post("/api/cards", new { code = "12345", number = 72, type = "TEMPORARY" })).Detail);
        Assert.Equal("code", (await admin.Post("/api/cards", new { code = "ab", number = 72, type = "TEMPORARY" })).Detail);
        Assert.Equal("type", (await admin.Post("/api/cards", new { code = "10", number = 72, type = "X" })).Detail);
        Assert.Equal("access", (await admin.Post("/api/cards", new { code = "10", number = 72, type = "PERMANENT", access = "X" })).Detail);
        Assert.Equal("ALL", _a.Q<string>("SELECT access FROM cards WHERE id=@id", new { id = r.Id }));

        // code-only change: nothing pending; number / type / access change: pending
        _a.Exec("UPDATE controllers SET download_pending = 0");
        Assert.Equal(204, (await admin.Put($"/api/cards/{r.Id}", new { code = "0077", number = 70, type = "TEMPORARY", access = "ALL" })).Code);
        Assert.Equal(0, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));
        Assert.Equal(204, (await admin.Put($"/api/cards/{r.Id}", new { code = "0077", number = 70, type = "TEMPORARY", access = "F_ONLY" })).Code);
        Assert.Equal(3, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));
        _a.Exec("UPDATE controllers SET download_pending = 0");
        Assert.Equal(204, (await admin.Put($"/api/cards/{r.Id}", new { code = "0077", number = 73, type = "TEMPORARY", access = "F_ONLY" })).Code);
        Assert.Equal(3, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));
        Assert.Equal("error.code_exists", (await admin.Put($"/api/cards/{r.Id}", new { code = "9", number = 73, type = "TEMPORARY" })).Error);
        Assert.Equal(404, (await admin.Put("/api/cards/99999", new { code = "9", number = 73, type = "TEMPORARY" })).Code);

        // disabled controllers are not marked
        _a.Exec("UPDATE controllers SET download_pending = 0, enabled = 0 WHERE id = 3");
        Assert.Equal(204, (await admin.Put($"/api/cards/{r.Id}", new { code = "0077", number = 74, type = "TEMPORARY", access = "F_ONLY" })).Code);
        Assert.Equal(2, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));
    }

    [Fact]
    public async Task Card_held_by_resident_or_visit_cannot_change_type_or_be_deleted()
    {
        var admin = await _a.AsAdmin();
        var porta = await _a.AsPorta();
        var perm = _a.NewCard("0300", 3000, "PERMANENT");
        _a.NewResident("Holder One", "F101", perm);
        var t = await admin.Put($"/api/cards/{perm}", new { code = "0300", number = 3000, type = "TEMPORARY", access = "ALL" });
        Assert.Equal(409, t.Code);
        Assert.Equal("error.card_in_use", t.Error);
        Assert.Equal("Holder One", t.Detail);
        var d = await admin.Delete($"/api/cards/{perm}");
        Assert.Equal("error.card_in_use", d.Error);
        Assert.Equal("Holder One", d.Detail);
        // other fields of a held card can change
        Assert.Equal(204, (await admin.Put($"/api/cards/{perm}", new { code = "0300", number = 3001, type = "PERMANENT", access = "L_ONLY" })).Code);

        var tmp = _a.NewCard("0301", 3002);
        var host = _a.NewResident("Host");
        Assert.Equal(201, (await porta.Post("/api/visits", new { category = "WORKER", card_id = tmp, name = "Worker W", arrival = Now() })).Code);
        var d2 = await admin.Delete($"/api/cards/{tmp}");
        Assert.Equal("error.card_in_use", d2.Error);
        Assert.Equal("Worker W", d2.Detail);
        Assert.Equal("error.card_in_use", (await admin.Put($"/api/cards/{tmp}", new { code = "0301", number = 3002, type = "PERMANENT", access = "ALL" })).Error);

        var free = _a.NewCard("0302", 3003);
        _a.Exec("UPDATE controllers SET download_pending = 0");
        Assert.Equal(204, (await admin.Delete($"/api/cards/{free}")).Code);
        Assert.Equal(3, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));
        Assert.Equal(404, (await admin.Delete($"/api/cards/{free}")).Code);
        _ = host;
    }

    [Fact]
    public async Task Card_limit_3008()
    {
        var admin = await _a.AsAdmin();
        using (var c = _a.Db.Open())
        using (var tx = c.BeginTransaction())
        {
            for (var i = 1; i <= 3008; i++) JantarAC.Service.Data.CardRepo.Insert(c, tx, (i % 10000).ToString("0000") + "", i, "TEMPORARY", "ALL");
            tx.Commit();
        }
        // codes repeat after 9999 only if i > 9999: not the case
        var r = await admin.Post("/api/cards", new { code = "9999", number = 16000000, type = "TEMPORARY" });
        Assert.Equal(409, r.Code);
        Assert.Equal("error.card_limit", r.Error);
    }

    [Fact]
    public async Task Cards_list_paged_and_searched()
    {
        var admin = await _a.AsAdmin();
        _a.NewCard("0002", 2); _a.NewCard("0001", 1); _a.NewCard("0500", 500);
        var all = await admin.Get("/api/cards");
        Assert.Equal(3, all.Json.GetProperty("total").GetInt64());
        Assert.Equal("0001", all.Json.GetProperty("rows")[0].GetProperty("code").GetString());
        Assert.Equal(1, (await admin.Get("/api/cards?q=500")).Json.GetProperty("total").GetInt64());
        Assert.Equal(0, (await admin.Get("/api/cards?page=2")).Json.GetProperty("rows").GetArrayLength());
    }

    // ---- users ----

    [Fact]
    public async Task Users_rules()
    {
        var admin = await _a.AsAdmin();
        var list = (await admin.Get("/api/users")).Json;
        Assert.Equal(2, list.GetArrayLength());
        Assert.False(list[0].TryGetProperty("password_hash", out _));

        var made = await admin.Post("/api/users", new { username = "newbie", name = "New B", password = "longenough1" });
        Assert.Equal(201, made.Code);
        Assert.Equal(("PORTA", "en"), _a.List<(string, string)>("SELECT role, lang FROM users WHERE username='newbie'").Single());
        Assert.Equal("error.username_exists", (await admin.Post("/api/users", new { username = "NEWBIE", name = "x", role = "PORTA", password = "longenough1" })).Error);
        var shortPw = await admin.Post("/api/users", new { username = "u2", name = "x", role = "PORTA", password = "short" });
        Assert.Equal(400, shortPw.Code);
        Assert.Equal("error.password_short", shortPw.Error);
        Assert.Equal("role", (await admin.Post("/api/users", new { username = "u2", name = "x", role = "ROOT", password = "longenough1" })).Detail);
        Assert.Equal("username", (await admin.Post("/api/users", new { username = "", name = "x", password = "longenough1" })).Detail);

        // the new user logs in and the password never appears in a list
        var s = _a.NewSession();
        Assert.Equal(200, (await s.Login("newbie", "longenough1")).Code);

        // set password
        Assert.Equal("error.password_short", (await admin.Put($"/api/users/{made.Id}/password", new { password = "1234567" })).Error);
        Assert.Equal(204, (await admin.Put($"/api/users/{made.Id}/password", new { password = "another-pass" })).Code);
        Assert.Equal(401, (await _a.NewSession().Login("newbie", "longenough1")).Code);
        Assert.Equal(200, (await _a.NewSession().Login("newbie", "another-pass")).Code);
        Assert.Equal(404, (await admin.Put("/api/users/999/password", new { password = "another-pass" })).Code);

        // edit; deactivate
        Assert.Equal(204, (await admin.Put($"/api/users/{made.Id}", new { name = "Renamed", role = "PORTA", active = false })).Code);
        Assert.Equal(401, (await _a.NewSession().Login("newbie", "another-pass")).Code);
        Assert.Equal(404, (await admin.Put("/api/users/999", new { name = "x", role = "PORTA", active = true })).Code);
    }

    [Fact]
    public async Task Last_admin_cannot_be_deactivated_or_demoted()
    {
        var admin = await _a.AsAdmin();
        var adminId = _a.Q<long>("SELECT id FROM users WHERE username='admin'");
        var r1 = await admin.Put($"/api/users/{adminId}", new { name = "A", role = "ADMIN", active = false });
        Assert.Equal(409, r1.Code);
        Assert.Equal("error.last_admin", r1.Error);
        Assert.Equal("error.last_admin", (await admin.Put($"/api/users/{adminId}", new { name = "A", role = "PORTA", active = true })).Error);
        Assert.Equal(204, (await admin.Put($"/api/users/{adminId}", new { name = "Renamed", role = "ADMIN", active = true })).Code);
        var second = await admin.Post("/api/users", new { username = "admin2", name = "Two", role = "ADMIN", password = "longenough1" });
        Assert.Equal(204, (await admin.Put($"/api/users/{adminId}", new { name = "A", role = "PORTA", active = true })).Code);
        // admin (now PORTA) is logged out; admin2 is the last admin
        var s2 = _a.NewSession();
        Assert.Equal(200, (await s2.Login("admin2", "longenough1")).Code);
        Assert.Equal("error.last_admin", (await s2.Put($"/api/users/{second.Id}", new { name = "Two", role = "ADMIN", active = false })).Error);
    }

    [Fact]
    public async Task Me_and_language()
    {
        var porta = await _a.AsPorta();
        Assert.Equal(204, (await porta.Put("/api/me/lang", new { lang = "hu" })).Code);
        Assert.Equal("hu", (await porta.Get("/api/me")).Json.GetProperty("lang").GetString());
        Assert.Equal("lang", (await porta.Put("/api/me/lang", new { lang = "de" })).Detail);
        Assert.Equal("hu", (await _a.NewSession().Login("porta", TestApp.PortaPw)).Json.GetProperty("lang").GetString());
    }

    // ---- controllers and doors ----

    [Fact]
    public async Task Controllers_list_enable_and_disabled_door_commands()
    {
        var admin = await _a.AsAdmin();
        var porta = await _a.AsPorta();
        var list = (await admin.Get("/api/controllers")).Json;
        Assert.Equal(3, list.GetArrayLength());
        foreach (var k in new[] { "id", "name", "address", "enabled", "online", "last_reply", "clock", "model", "download_pending" })
            Assert.True(list[0].TryGetProperty(k, out _), k);

        Assert.Equal(204, (await admin.Put("/api/controllers/1/enabled", new { enabled = false })).Code);
        Assert.Equal(0, _a.Q<long>("SELECT enabled FROM controllers WHERE id=1"));
        var gate = await porta.Post("/api/gates/1/open");
        Assert.Equal(409, gate.Code);
        Assert.Equal("error.controller_disabled", gate.Error);
        Assert.Equal("error.controller_disabled", (await porta.Put("/api/gates/1/hold", new { on = true })).Error);
        Assert.Equal("error.controller_disabled", (await porta.Put("/api/readers/1/disabled", new { disabled = true })).Error);
        Assert.Equal(0, _a.AuditCount("GATE_OPEN"));

        Assert.Equal(204, (await admin.Put("/api/controllers/1/enabled", new { enabled = true })).Code);
        Assert.Equal(1, _a.Q<long>("SELECT download_pending FROM controllers WHERE id=1"));
        Assert.Equal(404, (await admin.Put("/api/controllers/9/enabled", new { enabled = true })).Code);
        Assert.Equal(404, (await porta.Post("/api/gates/3/open")).Code);
        Assert.Equal(404, (await porta.Put("/api/readers/99/disabled", new { disabled = true })).Code);
        Assert.Equal("on", (await porta.Put("/api/gates/1/hold", new { })).Detail);
        Assert.Equal(202, (await porta.Post("/api/gates/1/open")).Code);

        var doors = (await porta.Get("/api/doors")).Json;
        Assert.Equal(2, doors.GetProperty("gates").GetArrayLength());
        Assert.Equal(5, doors.GetProperty("readers").GetArrayLength());
    }

    [Fact]
    public async Task Unknown_api_path_is_json_404_and_events_recent_works()
    {
        var porta = await _a.AsPorta();
        var r = await porta.Get("/api/does-not-exist");
        Assert.Equal(404, r.Code);
        Assert.Equal("error.not_found", r.Error);
        _a.Exec("INSERT INTO events (time, ctrl, reader, code, card_number) VALUES ('2026-12-19 10:00:00', 1, 1, 1, 5), ('2026-12-19 11:00:00', 1, 2, 2, 5)");
        var ev = (await porta.Get("/api/events/recent")).Json;
        Assert.Equal(2, ev.GetArrayLength());
        Assert.Equal("2026-12-19 11:00:00", ev[0].GetProperty("time").GetString());
        Assert.Equal(0, (await porta.Get("/api/residents/inside")).Json.GetProperty("f").GetInt32());
    }
}
