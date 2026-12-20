using JantarAC.Service.Data;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests;

/// <summary>Temp database file, migrated; deleted on Dispose.</summary>
public sealed class TestDb : IDisposable
{
    private readonly string _dir;
    public Db Db { get; }
    public string Path { get; }

    public TestDb(bool migrate = true)
    {
        _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "jantar-test-" + Guid.NewGuid().ToString("N"));
        Path = System.IO.Path.Combine(_dir, "sub", "test.db");
        Db = new Db(Path);
        if (migrate) Db.Migrate();
    }

    public SqliteConnection Open() => Db.Open();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
