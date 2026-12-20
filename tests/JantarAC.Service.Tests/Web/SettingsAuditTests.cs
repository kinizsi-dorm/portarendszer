namespace JantarAC.Service.Tests.Web;

public class SettingsAuditTests : IDisposable
{
    private readonly TestApp _a = new();
    public void Dispose() => _a.Dispose();

    [Fact]
    public async Task Settings_defaults_limits_and_nothing_saved_on_error()
    {
        var admin = await _a.AsAdmin();
        var g = await admin.Get("/api/settings");
        Assert.Equal(200, g.Code);
        Assert.Equal("02:30", g.Json.GetProperty("backup_time").GetString());
        Assert.Equal("3", g.Json.GetProperty("log_level").GetString());
        Assert.Equal("30", g.Json.GetProperty("log_keep_days").GetString());

        foreach (var ok in new object[] { new { backup_time = "00:00" }, new { backup_time = "23:59" }, new { log_keep_days = 7 },
                                          new { log_keep_days = 365 }, new { log_level = 0 }, new { log_level = 10 }, new { log_level = 1 } })
            Assert.Equal(204, (await admin.Put("/api/settings", ok)).Code);

        _a.Exec("UPDATE settings SET value = '30' WHERE key = 'log_keep_days'");
        var before = _a.List<string>("SELECT key || '=' || value FROM settings ORDER BY key");
        var bad = new (object Body, string Key)[]
        {
            (new { backup_time = "24:00" }, "backup_time"), (new { backup_time = "12:60" }, "backup_time"), (new { backup_time = "9:00" }, "backup_time"),
            (new { log_keep_days = 6 }, "log_keep_days"), (new { log_keep_days = 366 }, "log_keep_days"),
            (new { log_level = 2 }, "log_level"), (new { log_level = 11 }, "log_level"), (new { nope = 1 }, "nope"),
            (new { log_keep_days = 40, backup_time = "99:99" }, "backup_time"),
        };
        foreach (var (body, key) in bad)
        {
            var r = await admin.Put("/api/settings", body);
            Assert.Equal(400, r.Code);
            Assert.Equal("error.setting_invalid", r.Error);
            Assert.Equal(key, r.Detail);
        }
        Assert.Equal(before, _a.List<string>("SELECT key || '=' || value FROM settings ORDER BY key"));
    }

    [Fact]
    public async Task Settings_change_is_audited_per_key_and_log_level_applies_at_once()
    {
        var admin = await _a.AsAdmin();
        var before = _a.Q<long>("SELECT COUNT(*) FROM audit WHERE action = 'SETTINGS_CHANGE'");
        Assert.Equal(204, (await admin.Put("/api/settings", new { log_level = 10, backup_time = "03:30", log_keep_days = 30 })).Code);
        var rows = _a.List<string>("SELECT details FROM audit WHERE action = 'SETTINGS_CHANGE' ORDER BY id");
        Assert.Equal(before + 2, rows.Count);
        Assert.Contains("log_level 3 -> 10", rows);
        Assert.Contains("backup_time 02:30 -> 03:30", rows);
        Assert.Equal(10, _a.App.Services.GetRequiredService<TechLog>().Level);
    }

    [Fact]
    public async Task Each_user_action_writes_exactly_one_audit_row_and_log_is_newest_first()
    {
        var admin = await _a.AsAdmin();
        var porta = await _a.AsPorta();
        async Task<long> Count(string action) => await Task.FromResult(_a.AuditCount(action));
        async Task One(string action, Func<Task> act)
        {
            var n = await Count(action);
            await act();
            Assert.Equal(n + 1, await Count(action));
        }

        long card = 0, res = 0;
        await One("CARD_ADD", async () => card = (await admin.Post("/api/cards", new { code = "1", number = 11, type = "PERMANENT", access = "ALL" })).Id);
        var a = _a.LastAudit("CARD_ADD");
        Assert.Equal("0001", (string)a.card_code);
        Assert.Equal(11L, (long)a.card_number);
        Assert.Equal("admin", (string)a.user_name);
        await One("CARD_EDIT", async () => await admin.Put($"/api/cards/{card}", new { code = "1", number = 11, type = "PERMANENT", access = "F_ONLY" }));
        Assert.Contains("access ALL -> F_ONLY", (string)_a.LastAudit("CARD_EDIT").details);
        await One("RESIDENT_ADD", async () => res = (await admin.Post("/api/residents", new { name = "Anna", room = "L601", card_id = card })).Id);
        Assert.Equal("Anna", (string)_a.LastAudit("RESIDENT_ADD").person);
        await One("RESIDENT_EDIT", async () => await admin.Put($"/api/residents/{res}", new { name = "Anna B", room = "L601", card_id = card }));
        await One("BAN_SET", async () => await porta.Put($"/api/residents/{res}/ban", new { until = DateTime.Today.AddDays(2).ToString("yyyy-MM-dd"), note = "x" }));
        await One("RESIDENT_PHOTO", async () => await admin.Delete($"/api/residents/{res}/photo"));
        await One("RESIDENT_DELETE", async () => await admin.Delete($"/api/residents/{res}"));
        await One("CARD_DELETE", async () => await admin.Delete($"/api/cards/{card}"));
        long u = 0;
        await One("USER_ADD", async () => u = (await admin.Post("/api/users", new { username = "x1", name = "X", password = "password12" })).Id);
        await One("USER_EDIT", async () => await admin.Put($"/api/users/{u}", new { name = "X2", role = "PORTA", active = true }));
        await One("PASSWORD_SET", async () => await admin.Put($"/api/users/{u}/password", new { password = "password34" }));
        Assert.DoesNotContain("password", string.Join("|", _a.List<string>("SELECT COALESCE(details,'') FROM audit WHERE action IN ('USER_ADD','USER_EDIT','PASSWORD_SET')")));
        await One("BACKUP_DONE", async () => await admin.Post("/api/backup"));

        var log = await admin.Get("/api/log");
        Assert.Equal(200, log.Code);
        var times = log.Json.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("time").GetString()!).ToList();
        Assert.NotEmpty(times);
        Assert.Equal(times.OrderByDescending(x => x, StringComparer.Ordinal).ToList(), times);
    }
}
