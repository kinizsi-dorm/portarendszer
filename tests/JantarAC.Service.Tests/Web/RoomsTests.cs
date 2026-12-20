using JantarAC.Service.Data;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Web;

public class RoomsTests
{
    [Fact]
    public async Task Unknown_room_is_invalid()
    {
        using var a = new TestApp();
        var admin = await a.AsAdmin();
        Assert.True((await admin.Get("/api/rooms")).Json.GetArrayLength() > 0);
        var r = await admin.Post("/api/residents", new { name = "Z", room = "NO-SUCH-ROOM" });
        Assert.Equal(400, r.Code);
        Assert.Equal("error.invalid", r.Error);
    }

    [Fact]
    public async Task Restart_adds_no_rooms()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jantar-rooms-" + Guid.NewGuid().ToString("N"));
        var cfg = new AppConfig { Urls = "http://127.0.0.1:0", Database = Path.Combine(dir, "data", "jantar.db"), LogDir = Path.Combine(dir, "data", "Logs") };
        try
        {
            long Count()
            {
                using var c = new Db(cfg.Database).Open();
                return Dapper.SqlMapper.ExecuteScalar<long>(c, "SELECT COUNT(*) FROM rooms");
            }
            var app = TestApp.StartApp(cfg);
            await app.StopAsync(); await app.DisposeAsync();
            var first = Count();
            Assert.True(first > 0);
            app = TestApp.StartApp(cfg);
            await app.StopAsync(); await app.DisposeAsync();
            Assert.Equal(first, Count());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }
    }
}
