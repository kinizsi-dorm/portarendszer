using Dapper;
using JantarAC.Service.Data;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Data;

public class DbTests
{
    private static readonly string RoomsFile = System.IO.Path.Combine(AppContext.BaseDirectory, "rooms.txt");

    [Fact]
    public void Migrate_sets_user_version_1_and_creates_folder()
    {
        using var t = new TestDb();
        using var c = t.Open();
        Assert.Equal(1, c.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.True(File.Exists(t.Path));
        t.Db.Migrate(); // idempotent
        Assert.Equal(1, c.ExecuteScalar<int>("PRAGMA user_version"));
    }

    [Fact]
    public void Migrated_structure_equals_schema_file()
    {
        using var t = new TestDb();
        var sqlFile = System.IO.Path.Combine(AppContext.BaseDirectory, "sql", "001_init.sql");
        var refPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "jantar-ref-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var r = new SqliteConnection("Data Source=" + refPath))
            {
                r.Open();
                r.Execute(File.ReadAllText(sqlFile));
                using var c = t.Open();
                const string q = "SELECT type, name, tbl_name, sql FROM sqlite_master ORDER BY type, name";
                var a = c.Query<(string, string, string, string?)>(q).ToList();
                var b = r.Query<(string, string, string, string?)>(q).ToList();
                Assert.Equal(b, a);
                Assert.True(a.Count > 20);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(refPath);
        }
    }

    [Fact]
    public void Pragmas_are_set_on_each_connection()
    {
        using var t = new TestDb();
        for (var i = 0; i < 2; i++)
        {
            using var c = t.Open();
            Assert.Equal("wal", c.ExecuteScalar<string>("PRAGMA journal_mode"));
            Assert.Equal(1, c.ExecuteScalar<int>("PRAGMA foreign_keys"));
            Assert.Equal(5000, c.ExecuteScalar<int>("PRAGMA busy_timeout"));
        }
    }

    [Fact]
    public void LoadRooms_inserts_196_in_file_order_then_nothing()
    {
        using var t = new TestDb();
        var lines = File.ReadAllLines(RoomsFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        Assert.Equal(196, lines.Count);
        Assert.Equal(196, t.Db.LoadRooms(RoomsFile));
        using var c = t.Open();
        var names = RoomRepo.Names(c);
        Assert.Equal(lines, names);
        Assert.Contains("LMozgássérült", names);
        Assert.Equal(0, t.Db.LoadRooms(RoomsFile));
        Assert.Equal(0, t.Db.LoadRooms("/nonexistent/rooms.txt")); // rows exist: file not read
        Assert.Equal(196, c.ExecuteScalar<int>("SELECT COUNT(*) FROM rooms"));
    }

    [Fact]
    public void LoadRooms_handles_bom_crlf_blank_lines_and_missing_file()
    {
        using var t = new TestDb();
        Assert.Equal(-1, t.Db.LoadRooms(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nope-" + Guid.NewGuid() + ".txt")));
        var f = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rooms-" + Guid.NewGuid() + ".txt");
        try
        {
            File.WriteAllText(f, "");
            Assert.Equal(-1, t.Db.LoadRooms(f));
            File.WriteAllText(f, "\uFEFF F101 \r\n\r\nl601\r\n  \r\nLMozgássérült", new System.Text.UTF8Encoding(false));
            Assert.Equal(3, t.Db.LoadRooms(f));
            using var c = t.Open();
            Assert.Equal(new[] { "F101", "l601", "LMozgássérült" }, RoomRepo.Names(c));
            Assert.Equal("l601", RoomRepo.Find(c, null, " L601 "));
            Assert.True(RoomRepo.Exists(c, null, "F101"));
            Assert.False(RoomRepo.Exists(c, null, "f101"));
            Assert.Null(RoomRepo.Find(c, null, "X1"));
        }
        finally { File.Delete(f); }
    }
}
