using System.Security.Claims;
using System.Text.Json;
using JantarAC.Service.Data;
using JantarAC.Service.Hardware;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Web;

/// <summary>An error answered to the browser as {"error": key, "detail": text}.</summary>
public sealed class ApiException(int status, string key, string? detail = null) : Exception(key)
{
    public int Status { get; } = status;
    public string Key { get; } = key;
    public string? Detail { get; } = detail;

    public static ApiException Invalid(string field) => new(400, "error.invalid", field);
    public static ApiException NotFound() => new(404, "error.not_found");
    public static ApiException Conflict(string key, string? detail = null) => new(409, key, detail);
}

/// <summary>Shared services of the endpoint groups.</summary>
public sealed class Env(AppConfig cfg, Db db, TechLog log, Audit audit, WsHub ws, HardwareWorker hw,
    DoorService doors, CardService cards, ClockSync clock, JantarAC.Service.Jobs.DailyJobs jobs)
{
    public AppConfig Cfg { get; } = cfg;
    public Db Db { get; } = db;
    public TechLog Log { get; } = log;
    public Audit Audit { get; } = audit;
    public WsHub Ws { get; } = ws;
    public HardwareWorker Hw { get; } = hw;
    public DoorService Doors { get; } = doors;
    public CardService Cards { get; } = cards;
    public ClockSync Clock { get; } = clock;
    public JantarAC.Service.Jobs.DailyJobs Jobs { get; } = jobs;

    /// <summary>Runs <paramref name="f"/> in one transaction; commits when it returns, rolls back when it throws.</summary>
    public T Tx<T>(Func<SqliteConnection, SqliteTransaction, T> f)
    {
        using var c = Db.Open();
        using var tx = c.BeginTransaction();
        var r = f(c, tx);
        tx.Commit();
        return r;
    }

    public void Tx(Action<SqliteConnection, SqliteTransaction> f) => Tx<int>((c, t) => { f(c, t); return 0; });

    public T Read<T>(Func<SqliteConnection, T> f)
    {
        using var c = Db.Open();
        return f(c);
    }

    /// <summary>Calls hardware code after the database commit; a failure is logged and never fails the API call.</summary>
    public void Safe(Action a, string what)
    {
        try { a(); }
        catch (Exception ex) { Log.Error($"{what} failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    public void Changed(string type) => Ws.Broadcast(new WsChanged(type));
}

public static class Http
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static async Task<T> Body<T>(this HttpContext ctx) where T : class, new()
    {
        if (ctx.Request.ContentLength == 0) return new T();
        try
        {
            return await ctx.Request.ReadFromJsonAsync<T>(Json, ctx.RequestAborted) ?? new T();
        }
        catch (JsonException) { throw new ApiException(400, "error.invalid"); }
        catch (InvalidOperationException) { throw new ApiException(400, "error.invalid"); }
    }

    public static IResult Ok(object value) => Results.Json(value, Json);
    public static IResult Created(long id) => Results.Json(new { id }, Json, statusCode: 201);
    public static IResult NoContent() => Results.NoContent();
    public static IResult Accepted() => Results.StatusCode(202);

    public static long UserId(this HttpContext ctx) =>
        long.Parse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The acting user for audit rows: id and username.</summary>
    public static Actor Who(this HttpContext ctx) => new(ctx.UserId(), ctx.User.FindFirstValue(ClaimTypes.Name));

    /// <summary>Maps the error key returned by a hardware service to an API error.</summary>
    public static ApiException FromHw(string key) => key switch
    {
        "error.not_found" => new(404, key),
        "error.invalid" => new(400, key),
        _ => new(409, key),
    };

    // ---- validation helpers ----

    public static string Required(string? v, string field, int max)
    {
        var t = v?.Trim();
        if (string.IsNullOrEmpty(t) || t.Length > max) throw ApiException.Invalid(field);
        return t;
    }

    public static string? Optional(string? v, string field, int max)
    {
        var t = v?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (t.Length > max) throw ApiException.Invalid(field);
        return t;
    }

    /// <summary>1-4 digits, padded to 4.</summary>
    public static string? NormalizeCode(string? v)
    {
        var t = v?.Trim();
        if (string.IsNullOrEmpty(t) || t.Length > 4 || !t.All(char.IsAsciiDigit)) return null;
        return t.PadLeft(4, '0');
    }

    public static string CardCode(string? v, string field) => NormalizeCode(v) ?? throw ApiException.Invalid(field);

    public static int Rfid(long? v, string field) =>
        v is >= 1 and <= 16777215 ? (int)v.Value : throw ApiException.Invalid(field);

    public static readonly string[] CardTypes = ["PERMANENT", "TEMPORARY"];
    public static readonly string[] AccessLevels = ["ALL", "F_ONLY", "L_ONLY", "NONE"];

    public static string OneOf(string? v, string[] allowed, string field)
    {
        var t = v?.Trim();
        return t != null && allowed.Contains(t) ? t : throw ApiException.Invalid(field);
    }

    /// <summary>'YYYY-MM-DD HH:MM' to the stored 'YYYY-MM-DD HH:MM:00'.</summary>
    public static (DateTime Value, string Stored) DateTimeMinute(string? v, string field)
    {
        if (v == null || !DateTime.TryParseExact(v.Trim(), "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            throw ApiException.Invalid(field);
        return (d, Clock.Format(d));
    }

    public static string Date(string? v, string field)
    {
        if (v == null || !DateOnly.TryParseExact(v.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            throw ApiException.Invalid(field);
        return Clock.Format(d);
    }

    public static string Change(string field, object? old, object? now) => $"{field} {old ?? "-"} -> {now ?? "-"}";
}
