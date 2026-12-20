using Dapper;
using JantarAC.Service.Data;
using JantarAC.Service.Web;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Web;

public class InitAdminTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jantar-init-" + Guid.NewGuid().ToString("N"));
    private AppConfig Cfg => new() { Database = Path.Combine(_dir, "jantar.db"), LogDir = Path.Combine(_dir, "Logs"), ProgramDir = AppContext.BaseDirectory };

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static Func<string, string?> Input(params string?[] lines)
    {
        var q = new Queue<string?>(lines);
        return _ => q.Count > 0 ? q.Dequeue() : null;
    }

    [Fact]
    public void Creates_admin_with_english_and_hashed_password_and_loads_rooms()
    {
        var o = new StringWriter();
        Assert.Equal(0, InitAdmin.Run("boss", Cfg, Input("longpassword", "longpassword"), o));
        using var c = new Db(Cfg.Database).Open();
        var u = UserRepo.ByUsername(c, null, "boss")!;
        Assert.Equal("ADMIN", u.Role);
        Assert.Equal("en", u.Lang);
        Assert.True(u.Active);
        Assert.NotEqual("longpassword", u.PasswordHash);
        Assert.NotEqual(Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed,
            Auth.Hasher.VerifyHashedPassword(u, u.PasswordHash, "longpassword"));
        Assert.True(c.QuerySingle<long>("SELECT COUNT(*) FROM rooms") > 0);
    }

    [Fact]
    public void Existing_username_exits_1()
    {
        Assert.Equal(0, InitAdmin.Run("boss", Cfg, Input("longpassword", "longpassword"), new StringWriter()));
        var o = new StringWriter();
        Assert.Equal(1, InitAdmin.Run("boss", Cfg, Input("longpassword", "longpassword"), o));
        Assert.Contains("already exists", o.ToString());
    }

    [Fact]
    public void Short_or_different_passwords_are_asked_again()
    {
        var o = new StringWriter();
        Assert.Equal(0, InitAdmin.Run("boss", Cfg, Input("short", "short", "longpassword", "different1", "goodpassword", "goodpassword"), o));
        Assert.Contains("at least 8", o.ToString());
        Assert.Contains("not equal", o.ToString());
        using var c = new Db(Cfg.Database).Open();
        var u = UserRepo.ByUsername(c, null, "boss")!;
        Assert.NotEqual(Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed,
            Auth.Hasher.VerifyHashedPassword(u, u.PasswordHash, "goodpassword"));
    }
}
