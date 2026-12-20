using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Jantar.Driver;
using JantarAC.Service.Data;
using JantarAC.Service.Web;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Web;

/// <summary>A serial link that never answers (every read times out after a short pause).</summary>
public sealed class SilentLink : ISerialLink
{
    public bool IsOpen { get; private set; }
    public void Open() => IsOpen = true;
    public void Close() => IsOpen = false;
    public void DiscardInput() { }
    public void Write(ReadOnlySpan<byte> data) { }
    public int ReadByte(TimeSpan timeout) { Thread.Sleep(5); return -1; }
    public void Dispose() => Close();
}

public sealed record Reply(HttpStatusCode Status, JsonElement Json, byte[] Bytes)
{
    public int Code => (int)Status;
    public string? Error => Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("error", out var e) ? e.GetString() : null;
    public string? Detail => Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("detail", out var e) && e.ValueKind != JsonValueKind.Null ? e.ToString() : null;
    public long Id => Json.GetProperty("id").GetInt64();
}

/// <summary>The full service on a free port with a temp database and a silent serial link.</summary>
public sealed class TestApp : IDisposable
{
    public const string AdminPw = "adminpass1";
    public const string PortaPw = "portapass1";

    public string Dir { get; }
    public AppConfig Cfg { get; }
    public WebApplication App { get; }
    public Db Db { get; }
    public Uri BaseUri { get; }
    private readonly CookieContainer _cookies = new();
    private readonly HttpClientHandler _handler;
    public HttpClient Client { get; }

    public static string WebRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            var p = Path.Combine(d.FullName, "src", "JantarAC.Service", "wwwroot");
            if (Directory.Exists(p)) return p;
            d = d.Parent;
        }
        throw new DirectoryNotFoundException("wwwroot");
    }

    public TestApp(string? dir = null, bool seedUsers = true)
    {
        Dir = dir ?? Path.Combine(Path.GetTempPath(), "jantar-web-" + Guid.NewGuid().ToString("N"));
        Cfg = new AppConfig
        {
            Urls = "http://127.0.0.1:0",
            Database = Path.Combine(Dir, "data", "jantar.db"),
            LogDir = Path.Combine(Dir, "data", "Logs"),
        };
        App = StartApp(Cfg);
        Db = App.Services.GetRequiredService<Db>();
        BaseUri = new Uri(App.Urls.First());
        if (seedUsers)
        {
            using var c = Db.Open();
            if (UserRepo.ByUsername(c, null, "admin") == null)
            {
                UserRepo.Insert(c, null, "admin", "Admin One", "ADMIN", Auth.Hasher.HashPassword(new UserRow(), AdminPw));
                UserRepo.Insert(c, null, "porta", "Porta One", "PORTA", Auth.Hasher.HashPassword(new UserRow(), PortaPw));
            }
        }
        _handler = new HttpClientHandler { CookieContainer = _cookies, AllowAutoRedirect = false, UseCookies = true };
        Client = new HttpClient(_handler) { BaseAddress = BaseUri };
    }

    public static WebApplication StartApp(AppConfig cfg)
    {
        // The hardware services are implemented by another module; retry while they are still stubs.
        for (var attempt = 0; ; attempt++)
        {
            var app = AppHost.Build(cfg, new SilentLink(), null, WebRoot());
            try
            {
                app.StartAsync().GetAwaiter().GetResult();
                return app;
            }
            catch (NotImplementedException) when (attempt < 3)
            {
                try { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch (Exception) { }
                Thread.Sleep(2000);
            }
        }
    }

    /// <summary>A second client with its own cookie jar.</summary>
    public TestApp.Session NewSession() => new(BaseUri);

    public sealed class Session : IDisposable
    {
        public CookieContainer Cookies { get; } = new();
        public HttpClient Client { get; }
        public Uri BaseUri { get; }
        public Session(Uri baseUri)
        {
            BaseUri = baseUri;
            Client = new HttpClient(new HttpClientHandler { CookieContainer = Cookies, AllowAutoRedirect = false }) { BaseAddress = baseUri };
        }
        public void Dispose() => Client.Dispose();

        public async Task<Reply> Send(string method, string path, object? body = null, HttpContent? content = null)
        {
            using var req = new HttpRequestMessage(new HttpMethod(method), path);
            if (content != null) req.Content = content;
            else if (body != null) req.Content = JsonContent.Create(body, options: Http.Json);
            using var res = await Client.SendAsync(req);
            var bytes = await res.Content.ReadAsByteArrayAsync();
            JsonElement json = default;
            if (bytes.Length > 0 && res.Content.Headers.ContentType?.MediaType == "application/json")
                json = JsonDocument.Parse(bytes).RootElement.Clone();
            return new Reply(res.StatusCode, json, bytes);
        }
        public Task<Reply> Get(string p) => Send("GET", p);
        public Task<Reply> Post(string p, object? b = null) => Send("POST", p, b);
        public Task<Reply> Put(string p, object? b = null) => Send("PUT", p, b);
        public Task<Reply> Delete(string p) => Send("DELETE", p);

        public async Task<Reply> Login(string user, string pw) => await Post("/api/login", new { username = user, password = pw });
    }

    private Session? _main;
    public Session Main => _main ??= new Session(BaseUri);

    /// <summary>Main session logged in as ADMIN.</summary>
    public async Task<Session> AsAdmin()
    {
        var s = new Session(BaseUri);
        var r = await s.Login("admin", AdminPw);
        Assert.Equal(200, r.Code);
        return s;
    }

    public async Task<Session> AsPorta()
    {
        var s = new Session(BaseUri);
        var r = await s.Login("porta", PortaPw);
        Assert.Equal(200, r.Code);
        return s;
    }

    // ---- database helpers ----
    public T Q<T>(string sql, object? p = null) { using var c = Db.Open(); return c.ExecuteScalar<T>(sql, p)!; }
    public List<T> List<T>(string sql, object? p = null) { using var c = Db.Open(); return c.Query<T>(sql, p).AsList(); }
    public void Exec(string sql, object? p = null) { using var c = Db.Open(); c.Execute(sql, p); }
    public long AuditCount(string action) => Q<long>("SELECT COUNT(*) FROM audit WHERE action = @action", new { action });
    public dynamic LastAudit(string action) { using var c = Db.Open(); return c.QueryFirst("SELECT * FROM audit WHERE action = @action ORDER BY id DESC", new { action }); }

    public long NewCard(string code, int number, string type = "TEMPORARY", string access = "ALL")
    {
        using var c = Db.Open();
        return CardRepo.Insert(c, null, code, number, type, access);
    }

    public long NewResident(string name, string room = "F101", long? cardId = null)
    {
        using var c = Db.Open();
        return ResidentRepo.Insert(c, null, name, room, cardId, null);
    }

    public void Dispose()
    {
        Client.Dispose();
        _main?.Dispose();
        try { App.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); } catch (Exception) { }
        try { App.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch (Exception) { }
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch (Exception) { }
    }
}
