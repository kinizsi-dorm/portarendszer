using Serilog;
using Serilog.Core;

namespace JantarAC.Service;

/// <summary>
/// Technical log file (spec section 13): one Serilog file per day, service-YYYYMMDD.log.
/// A line is written when its level (0, 1, 3 or 10) is at or below the setting log_level.
/// English only; never passwords.
/// </summary>
public sealed class TechLog : IDisposable
{
    private readonly Logger? _file;
    private volatile int _level = 3;

    /// <summary>Raised for every line that passes the level filter (used by tests).</summary>
    public event Action<int, string>? Written;

    public TechLog(string? logDir, int keepDays)
    {
        if (logDir is null) return;
        Directory.CreateDirectory(logDir);
        _file = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(Path.Combine(logDir, "service-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: keepDays,
                shared: false,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} {Message:lj}{NewLine}")
            .CreateLogger();
    }

    /// <summary>Current log_level: 0, 1, 3 or 10. Takes effect at once.</summary>
    public int Level { get => _level; set => _level = value; }

    public bool IsOn(int level) => level <= _level;

    public void Write(int level, string message)
    {
        if (level > _level) return;
        _file?.Information("[{Level}] {Text}", level, message);
        Written?.Invoke(level, message);
    }

    public void Start(string m) => Write(0, m);
    public void Error(string m) => Write(1, m);
    public void Info(string m) => Write(3, m);
    public void Raw(string m) => Write(10, m);

    public void Dispose() => _file?.Dispose();
}
