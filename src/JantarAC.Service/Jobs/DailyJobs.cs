using System.Globalization;
using JantarAC.Service.Data;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Jobs;

/// <summary>
/// Checks the clock once a minute and runs the backup once per day at backup_time (spec section 13).
/// At start a backup runs at once when the newest backup is older than 24 h (or there is none).
/// </summary>
public sealed class DailyJobs(AppConfig cfg, Db db, Audit audit, TechLog log) : IHostedService, IDisposable
{
    public const string FilePrefix = "jantar_";
    private readonly object _lock = new();
    private Timer? _timer;
    private DateTime _lastTick;
    private DateOnly? _lastRunDay;

    /// <summary>The clock; replaced by tests.</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _lastTick = Now();
        StartupCheck();
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        _timer = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>Backup at once when the newest backup is older than 24 h or missing.</summary>
    public void StartupCheck()
    {
        try
        {
            var newest = ListBackups().FirstOrDefault();
            var now = Now();
            if (newest == null || now - newest.LastWriteTime > TimeSpan.FromHours(24))
            {
                BackupNow(Actor.Service);
                _lastRunDay = DateOnly.FromDateTime(now);
            }
        }
        catch (Exception ex) { log.Error($"startup backup failed: {ex.Message}"); }
    }

    /// <summary>One minute check: runs the backup when backup_time passed since the last check and none ran today.</summary>
    public void Tick()
    {
        try
        {
            lock (_lock)
            {
                var now = Now();
                var last = _lastTick;
                _lastTick = now;
                string? setting;
                using (var c = db.Open()) setting = SettingRepo.Get(c, null, "backup_time");
                if (setting == null || !TimeOnly.TryParseExact(setting, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                    return;
                var today = DateOnly.FromDateTime(now);
                var due = today.ToDateTime(at);
                if (due > last && due <= now && _lastRunDay != today)
                {
                    _lastRunDay = today;
                    BackupNow(Actor.Service);
                }
            }
        }
        catch (Exception ex) { log.Error($"daily job failed: {ex.Message}"); }
    }

    /// <summary>VACUUM INTO the backup folder, check the copy, delete old backups. Returns the file name.
    /// A failure is audited as BACKUP_FAILED, the copy deleted and the exception rethrown.</summary>
    public string BackupNow(Actor by)
    {
        var now = Now();
        var name = $"{FilePrefix}{now:yyyyMMdd_HHmm}.db";
        var dir = cfg.BackupDir;
        var path = Path.Combine(dir, name);
        try
        {
            Directory.CreateDirectory(dir);
            if (File.Exists(path)) File.Delete(path);
            using (var c = db.Open())
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "VACUUM INTO $file";
                cmd.Parameters.AddWithValue("$file", path);
                cmd.ExecuteNonQuery();
            }
            var check = IntegrityCheck(path);
            if (check != "ok") throw new InvalidOperationException("integrity_check: " + check);
            DeleteOld(dir, now);
            audit.Write(by, "BACKUP_DONE", details: name);
            log.Info($"backup done {name}");
            return name;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
            audit.Write(by, "BACKUP_FAILED", details: ex.Message, ok: false);
            log.Error($"backup failed: {ex.Message}");
            throw;
        }
    }

    private static string IntegrityCheck(string path)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        using var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check";
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    private void DeleteOld(string dir, DateTime now)
    {
        foreach (var f in new DirectoryInfo(dir).GetFiles(FilePrefix + "*.db"))
        {
            if (now - f.LastWriteTime <= TimeSpan.FromDays(30)) continue;
            try { f.Delete(); }
            catch (IOException ex) { log.Error($"old backup {f.Name} not deleted: {ex.Message}"); }
        }
    }

    /// <summary>Backup files, newest first.</summary>
    public List<FileInfo> ListBackups()
    {
        if (!Directory.Exists(cfg.BackupDir)) return [];
        return new DirectoryInfo(cfg.BackupDir).GetFiles(FilePrefix + "*.db")
            .OrderByDescending(f => f.LastWriteTime).ThenByDescending(f => f.Name).ToList();
    }
}
