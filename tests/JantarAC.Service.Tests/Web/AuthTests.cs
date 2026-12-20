using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace JantarAC.Service.Tests.Web;

public class AuthTests : IDisposable
{
    private readonly TestApp _a = new();
    public void Dispose() => _a.Dispose();

    [Fact]
    public async Task Api_without_cookie_is_401_json()
    {
        foreach (var path in new[] { "/api/me", "/api/visits/open", "/api/residents", "/api/doors", "/api/log", "/api/nothing" })
        {
            var r = await _a.Main.Get(path);
            Assert.Equal(401, r.Code);
            Assert.Equal("error.unauthorized", r.Error);
        }
        var p = await _a.Main.Post("/api/visits", new { });
        Assert.Equal(401, p.Code);
        Assert.Equal(401, (await _a.Main.Post("/api/logout")).Code);
    }

    [Fact]
    public async Task Login_ok_and_failed_are_audited_without_password()
    {
        var bad = await _a.Main.Login("admin", "wrong-password");
        Assert.Equal(401, bad.Code);
        Assert.Equal("error.login_failed", bad.Error);
        var unknown = await _a.Main.Login("nobody", "whatever1");
        Assert.Equal("error.login_failed", unknown.Error);
        Assert.Equal(2, _a.AuditCount("LOGIN_FAILED"));
        var row = _a.LastAudit("LOGIN_FAILED");
        Assert.Equal("nobody", (string)row.details);
        Assert.Equal(0L, (long)row.ok);
        Assert.DoesNotContain("whatever1", string.Join("|", _a.List<string>("SELECT COALESCE(details,'') || COALESCE(person,'') FROM audit")));

        var ok = await _a.Main.Login("admin", TestApp.AdminPw);
        Assert.Equal(200, ok.Code);
        Assert.Equal("ADMIN", ok.Json.GetProperty("role").GetString());
        Assert.Equal("en", ok.Json.GetProperty("lang").GetString());
        Assert.Equal("Admin One", ok.Json.GetProperty("name").GetString());
        Assert.Equal(1, _a.AuditCount("LOGIN"));
        var a = _a.LastAudit("LOGIN");
        Assert.Equal("admin", (string)a.user_name);
        Assert.Equal("admin", (string)a.details);
        Assert.NotNull(a.user_id);

        var me = await _a.Main.Get("/api/me");
        Assert.Equal(200, me.Code);
        Assert.Equal("admin", _a.Q<string>("SELECT username FROM users WHERE id = @id", new { id = me.Json.GetProperty("id").GetInt64() }));
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var s = await _a.AsPorta();
        Assert.Equal(200, (await s.Get("/api/me")).Code);
        Assert.Equal(204, (await s.Post("/api/logout")).Code);
        Assert.Equal(401, (await s.Get("/api/me")).Code);
    }

    [Fact]
    public async Task Inactive_user_cannot_log_in_and_is_logged_out()
    {
        var s = await _a.AsPorta();
        _a.Exec("UPDATE users SET active = 0 WHERE username = 'porta'");
        var r = await s.Get("/api/me");
        Assert.Equal(401, r.Code);
        var login = await _a.NewSession().Login("porta", TestApp.PortaPw);
        Assert.Equal(401, login.Code);
        Assert.Equal("error.login_failed", login.Error);
    }

    [Fact]
    public async Task Role_change_logs_out()
    {
        var s = await _a.AsPorta();
        Assert.Equal(200, (await s.Get("/api/visits/open")).Code);
        _a.Exec("UPDATE users SET role = 'ADMIN' WHERE username = 'porta'");
        Assert.Equal(401, (await s.Get("/api/visits/open")).Code);
    }

    [Fact]
    public async Task Wrong_role_is_403()
    {
        var s = await _a.AsPorta();
        var r = await s.Get("/api/users");
        Assert.Equal(403, r.Code);
        Assert.Equal("error.forbidden", r.Error);
    }

    [Fact]
    public async Task Cookie_lifetimes_porta_400_days_admin_session()
    {
        var porta = await _a.AsPorta();
        var pc = porta.Cookies.GetCookies(_a.BaseUri).Cast<Cookie>().Single();
        Assert.True(pc.Expires > DateTime.Now.AddDays(399), pc.Expires.ToString());
        var admin = await _a.AsAdmin();
        var ac = admin.Cookies.GetCookies(_a.BaseUri).Cast<Cookie>().Single();
        Assert.Equal(DateTime.MinValue, ac.Expires); // session cookie, 12 h inactivity inside the ticket
    }

    [Fact]
    public async Task Cookie_is_renewed_on_every_request()
    {
        var s = await _a.AsAdmin();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        using var res = await s.Client.SendAsync(req);
        Assert.True(res.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Page_redirects()
    {
        async Task<(int, string?)> Page(TestApp.Session s, string path)
        {
            using var res = await s.Client.GetAsync(path);
            return ((int)res.StatusCode, res.Headers.Location?.ToString());
        }
        var anon = _a.NewSession();
        Assert.Equal((302, "/login.html"), await Page(anon, "/"));
        Assert.Equal((302, "/login.html"), await Page(anon, "/index.html"));
        Assert.Equal((302, "/login.html"), await Page(anon, "/admin.html"));
        Assert.Equal(200, (await Page(anon, "/login.html")).Item1);
        Assert.Equal(200, (await Page(anon, "/css/app.css")).Item1);
        Assert.Equal(200, (await Page(anon, "/i18n/en.json")).Item1);

        var porta = await _a.AsPorta();
        Assert.Equal((302, "/index.html"), await Page(porta, "/"));
        Assert.Equal(200, (await Page(porta, "/index.html")).Item1);
        Assert.Equal((302, "/index.html"), await Page(porta, "/admin.html"));
        Assert.Equal((302, "/index.html"), await Page(porta, "/login.html"));

        var admin = await _a.AsAdmin();
        Assert.Equal((302, "/admin.html"), await Page(admin, "/"));
        Assert.Equal(200, (await Page(admin, "/admin.html")).Item1);
        Assert.Equal((302, "/admin.html"), await Page(admin, "/index.html"));
        Assert.Equal((302, "/admin.html"), await Page(admin, "/login.html"));
    }

    private static async Task<List<JsonElement>> Receive(ClientWebSocket ws, int count)
    {
        var list = new List<JsonElement>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buf = new byte[16384];
        while (list.Count < count)
        {
            var sb = new StringBuilder();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buf, cts.Token);
                sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
            } while (!r.EndOfMessage);
            list.Add(JsonDocument.Parse(sb.ToString()).RootElement.Clone());
        }
        return list;
    }

    [Fact]
    public async Task WebSocket_needs_cookie_and_greets_with_controllers_and_doors()
    {
        var uri = new Uri(_a.BaseUri, "/ws");
        var wsUri = new UriBuilder(uri) { Scheme = "ws" }.Uri;

        using (var anon = new ClientWebSocket())
            await Assert.ThrowsAsync<WebSocketException>(() => anon.ConnectAsync(wsUri, CancellationToken.None));

        var s = await _a.AsPorta();
        using var ws = new ClientWebSocket();
        ws.Options.Cookies = s.Cookies;
        await ws.ConnectAsync(wsUri, CancellationToken.None);
        var msgs = await Receive(ws, 2);
        Assert.Equal(new[] { "controllers", "doors" }, msgs.Select(m => m.GetProperty("type").GetString()).OrderBy(x => x).ToArray());
        var ctrl = msgs.Single(m => m.GetProperty("type").GetString() == "controllers");
        Assert.Equal(3, ctrl.GetProperty("controllers").GetArrayLength());
        Assert.True(ctrl.TryGetProperty("com_ok", out _));
        var doors = msgs.Single(m => m.GetProperty("type").GetString() == "doors");
        Assert.True(doors.TryGetProperty("gates", out _) && doors.TryGetProperty("readers", out _));

        // a broadcast reaches the open socket
        var admin = await _a.AsAdmin();
        var c = await admin.Post("/api/cards", new { code = "1", number = 5, type = "TEMPORARY", access = "ALL" });
        Assert.Equal(201, c.Code);
        var next = default(JsonElement);
        for (var i = 0; i < 5; i++) // CardAdd also pushes a `controllers` message (download pending)
        {
            next = (await Receive(ws, 1))[0];
            if (next.GetProperty("type").GetString() == "cards") break;
        }
        Assert.Equal("cards", next.GetProperty("type").GetString());
        Assert.True(next.GetProperty("changed").GetBoolean());
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
    }
}
