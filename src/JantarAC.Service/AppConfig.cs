namespace JantarAC.Service;

/// <summary>The three values of appsettings.json plus the fixed paths derived from them (spec section 13).</summary>
public sealed class AppConfig
{
    public string Urls { get; init; } = "http://127.0.0.1:8080";
    public string Database { get; init; } = @"C:\ProgramData\JantarAC\jantar.db";
    public string LogDir { get; init; } = @"C:\ProgramData\JantarAC\Logs";

    /// <summary>Fixed: the bus is always on COM1.</summary>
    public string PortName { get; init; } = "COM1";

    /// <summary>Program folder: rooms.txt, sql/, hw/ and wwwroot/ live here.</summary>
    public string ProgramDir { get; init; } = AppContext.BaseDirectory;

    /// <summary>C:\ProgramData\JantarAC: the folder of the database file.</summary>
    public string DataDir => Path.GetDirectoryName(Path.GetFullPath(Database)) ?? ".";
    public string BackupDir => Path.Combine(DataDir, "Backup");
    public string KeysDir => Path.Combine(DataDir, "Keys");

    public static AppConfig Load(IConfiguration cfg) => new()
    {
        Urls = cfg["Urls"] ?? "http://127.0.0.1:8080",
        Database = cfg["Database"] ?? @"C:\ProgramData\JantarAC\jantar.db",
        LogDir = cfg["LogDir"] ?? @"C:\ProgramData\JantarAC\Logs",
    };
}
