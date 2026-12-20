using Dapper;
using JantarAC.Service.Data;
using JantarAC.Service.Jobs;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Jobs;

public class DailyJobsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jantar-jobs-" + Guid.NewGuid().ToString("N"));
    private readonly AppConfig _cfg;
    private readonly Db _db;
    private readonly TechLog _log;
    private readonly Audit _audit;
    private DateTime _now = new(2026, 3, 10, 1, 0, 0);

    public DailyJobsTests()
    {
        _cfg = new AppConfig { Database = Path.Combine(_dir, "data", "jantar.db"), LogDir = Path.Combine(_dir, "Logs") };
        Directory.CreateDirectory(_cfg.DataDir);
        _db = new Db(_cfg.Database);
        _db.Migrate();
        _log = new TechLog(_cfg.LogDir, 30);
        _audit = new Audit(_db, _log);
    }

    public void Dispose()
    {
        _log.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private DailyJobs Jobs() => new(_cfg, _db, _audit, _log) { Now = () => _now };
    private int Files() => Directory.Exists(_cfg.BackupDir) ? Directory.GetFiles(_cfg.BackupDir, "jantar_*.db").Length : 0;
    private long Audits(string a) { using var c = _db.Open(); return c.QuerySingle<long>("SELECT COUNT(*) FROM audit WHERE action = @a", new { a }); }

    [Fact]
    public void Runs_once_per_day_at_backup_time()
    {
        var j = Jobs();
        j.Tick(); // 01:00, before backup_time 02:30
        Assert.Equal(0, Files());
        _now = _now.AddHours(1); j.Tick();
        Assert.Equal(0, Files());
        _now = new DateTime(2026, 3, 10, 2, 30, 20); j.Tick();
        Assert.Equal(1, Files());
        Assert.True(File.Exists(Path.Combine(_cfg.BackupDir, "jantar_20260310_0230.db")));
        _now = _now.AddMinutes(1); j.Tick();
        _now = _now.AddHours(5); j.Tick();
        Assert.Equal(1, Files());
        Assert.Equal(1, Audits("BACKUP_DONE"));
        _now = new DateTime(2026, 3, 11, 2, 31, 0); j.Tick(); // next day, a tick after backup_time
        Assert.Equal(2, Files());
        Assert.Equal(2, Audits("BACKUP_DONE"));
    }

    [Fact]
    public void Startup_backs_up_only_when_newest_is_older_than_24h_or_missing()
    {
        _now = DateTime.Now; // file times are real, so the injected clock starts at real now
        var j = Jobs();
        j.StartupCheck();
        Assert.Equal(1, Files());
        j.StartupCheck(); // fresh backup exists
        Assert.Equal(1, Files());
        _now = _now.AddHours(25);
        j.StartupCheck();
        Assert.Equal(2, Files());
    }

    [Fact]
    public void Old_backups_are_deleted_and_copy_is_valid()
    {
        Directory.CreateDirectory(_cfg.BackupDir);
        var old = Path.Combine(_cfg.BackupDir, "jantar_20250101_0000.db");
        File.WriteAllText(old, "x");
        File.SetLastWriteTime(old, _now.AddDays(-31));
        var other = Path.Combine(_cfg.BackupDir, "notes.txt");
        File.WriteAllText(other, "keep");
        File.SetLastWriteTime(other, _now.AddDays(-90));
        var name = Jobs().BackupNow(Actor.Service);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(other));
        using var c = new SqliteConnection($"Data Source={Path.Combine(_cfg.BackupDir, name)};Mode=ReadOnly;Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM rooms";
        Assert.NotNull(cmd.ExecuteScalar());
    }

    [Fact]
    public void Same_minute_replaces_the_file_and_failure_is_audited()
    {
        var j = Jobs();
        j.BackupNow(Actor.Service);
        j.BackupNow(Actor.Service);
        Assert.Equal(1, Files());
        Assert.Equal(2, Audits("BACKUP_DONE"));

        // a directory where the file should be makes the copy fail
        _now = _now.AddMinutes(5);
        var blocked = Path.Combine(_cfg.BackupDir, $"jantar_{_now:yyyyMMdd_HHmm}.db");
        Directory.CreateDirectory(blocked);
        Assert.ThrowsAny<Exception>(() => j.BackupNow(Actor.Service));
        Assert.Equal(1, Audits("BACKUP_FAILED"));
        using var c = _db.Open();
        Assert.Equal(0, c.QuerySingle<long>("SELECT ok FROM audit WHERE action = 'BACKUP_FAILED'"));
    }
}
