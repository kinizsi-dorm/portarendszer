using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Data;

/// <summary>SQLite connection factory, migrations and one-time rooms load.</summary>
public sealed class Db
{
    static Db()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private readonly string _connectionString;

    public string Path { get; }

    public Db(string path)
    {
        Path = path;
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
    }

    /// <summary>Opens a connection with WAL, foreign keys and busy timeout set.</summary>
    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>Applies sql/NNN_*.sql files newer than PRAGMA user_version, each in one transaction.</summary>
    public void Migrate()
    {
        using var c = Open();
        var version = Convert.ToInt32(Scalar(c, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "sql");
        var files = new List<(int Number, string File)>();
        if (Directory.Exists(dir))
        {
            foreach (var f in Directory.GetFiles(dir, "*.sql"))
            {
                var name = System.IO.Path.GetFileName(f);
                var digits = new string(name.TakeWhile(char.IsAsciiDigit).ToArray());
                if (digits.Length > 0) files.Add((int.Parse(digits, CultureInfo.InvariantCulture), f));
            }
        }
        foreach (var (number, file) in files.OrderBy(x => x.Number))
        {
            if (number <= version) continue;
            var script = File.ReadAllText(file, Encoding.UTF8);
            using var tx = c.BeginTransaction();
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = script;
                cmd.ExecuteNonQuery();
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "PRAGMA user_version = " + number.ToString(CultureInfo.InvariantCulture);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            version = number;
        }
    }

    /// <summary>Loads rooms.txt into an empty rooms table. Returns the count, 0 when rooms exist, -1 when the file is missing or empty.</summary>
    public int LoadRooms(string roomsFile)
    {
        using var c = Open();
        if (Convert.ToInt64(Scalar(c, "SELECT COUNT(*) FROM rooms"), CultureInfo.InvariantCulture) > 0) return 0;
        if (!File.Exists(roomsFile)) return -1;
        var names = File.ReadAllText(roomsFile, new UTF8Encoding(false))
            .Split('\n')
            .Select(l => l.Trim(' ', '\r', '\t'))
            .Where(l => l.Length > 0)
            .ToList();
        if (names.Count == 0) return -1;
        using var tx = c.BeginTransaction();
        foreach (var n in names)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO rooms (name) VALUES ($n)";
            cmd.Parameters.AddWithValue("$n", n);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return names.Count;
    }

    private static object? Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
