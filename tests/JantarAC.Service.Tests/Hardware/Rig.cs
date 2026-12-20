using Dapper;
using Jantar.Driver;
using JantarAC.Service.Data;
using JantarAC.Service.Hardware;
using JantarAC.Service.Web;
using Microsoft.Data.Sqlite;

namespace JantarAC.Service.Tests.Hardware;

/// <summary>One audit row as the tests see it.</summary>
public sealed class AuditRec
{
    public string Action { get; set; } = "";
    public string? CardCode { get; set; }
    public int? CardNumber { get; set; }
    public string? Person { get; set; }
    public string? Place { get; set; }
    public string? Details { get; set; }
    public bool Ok { get; set; }
    public string? UserName { get; set; }
}

/// <summary>Test rig: migrated temp database, fake bus with three controllers and the hardware services.</summary>
public sealed class Rig : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<object> _sent = [];
    private readonly List<(int Level, string Text)> _lines = [];

    public TestDb T { get; } = new();
    public FakeBus Bus { get; } = new();
    public TechLog Log { get; } = new(null, 0);
    public WsHub Hub { get; } = new();
    public Audit Audit { get; }
    public AppConfig Cfg { get; }
    public HardwareWorker Worker { get; }
    public DoorService Doors { get; }
    public CardService Cards { get; }
    public ClockSync Clock { get; }
    public static readonly Actor Admin = new(null, "admin");

    public Rig(int logLevel = 3)
    {
        Log.Level = logLevel;
        Log.Written += (l, m) => { lock (_lock) _lines.Add((l, m)); };
        Hub.Sent += m => { lock (_lock) _sent.Add(m); };
        Audit = new Audit(T.Db, Log);
        Cfg = new AppConfig { Database = T.Path, ProgramDir = AppContext.BaseDirectory };
        Worker = new HardwareWorker(Cfg, T.Db, Log, Audit, Hub, Bus) { AutoPoll = false };
        Doors = new DoorService(Worker, T.Db, Log, Audit);
        Cards = new CardService(Worker, T.Db, Log, Audit, Hub, Cfg);
        Clock = new ClockSync(Worker, Audit, Log);
    }

    /// <summary>Starts the worker, waits for the startup jobs and clears frames, messages, log lines and audit.</summary>
    public async Task Start(bool clear = true)
    {
        await Worker.StartAsync(CancellationToken.None);
        await Worker.Idle().WaitAsync(TimeSpan.FromSeconds(10));
        if (!clear) return;
        Clear();
        using var c = Open();
        c.Execute("DELETE FROM audit");
    }

    public void Clear()
    {
        Bus.ClearFrames();
        lock (_lock)
        {
            _sent.Clear();
            _lines.Clear();
        }
    }

    public Task Idle() => Worker.Idle().WaitAsync(TimeSpan.FromSeconds(10));

    public List<object> Sent { get { lock (_lock) return [.. _sent]; } }
    public List<T1> Messages<T1>() => Sent.OfType<T1>().ToList();
    public List<(int Level, string Text)> Lines { get { lock (_lock) return [.. _lines]; } }

    public SqliteConnection Open() => T.Open();

    public List<AuditRec> AuditRows()
    {
        using var c = Open();
        return c.Query<AuditRec>("SELECT action, card_code AS CardCode, card_number AS CardNumber, person, place, details, ok, user_name AS UserName FROM audit ORDER BY id").AsList();
    }

    public List<AuditRec> AuditRows(string action) => AuditRows().Where(a => a.Action == action).ToList();

    // ---- seed helpers ----

    public long Card(string code, int number, string type = "PERMANENT", string access = "ALL")
    {
        using var c = Open();
        return CardRepo.Insert(c, null, code, number, type, access);
    }

    public long Resident(string name, long? cardId)
    {
        using var c = Open();
        c.Execute("INSERT OR IGNORE INTO rooms (name) VALUES ('F101')");
        return ResidentRepo.Insert(c, null, name, "F101", cardId, null);
    }

    public long Visit(long cardId, string name, string? departure, string category = "WORKER")
    {
        using var c = Open();
        return VisitRepo.Insert(c, null, new NewVisit
        {
            Category = category, CardId = cardId, Name = name, Arrival = "2026-12-19 10:00:00", Departure = departure,
        });
    }

    public void Checkout(long visitId)
    {
        using var c = Open();
        VisitRepo.Checkout(c, null, visitId, "2026-12-19 12:00:00", null);
    }

    public void SetEnabled(long id, bool enabled)
    {
        using var c = Open();
        ControllerRepo.SetEnabled(c, null, id, enabled);
        Worker.ControllersChanged();
    }

    public void SetPending(long id, bool pending)
    {
        using var c = Open();
        ControllerRepo.SetPending(c, null, id, pending);
    }

    public bool Pending(long id)
    {
        using var c = Open();
        return ControllerRepo.Get(c, null, id)!.DownloadPending;
    }

    /// <summary>A 24-byte card record as stored on a controller.</summary>
    public static byte[] Rec(int rfid, byte group = 1, byte flags = 0) =>
        new CardRecord(rfid, group, false, null).ToBytes() is var b ? Set(b, flags) : b;

    private static byte[] Set(byte[] b, byte flags)
    {
        b[4] = flags;
        return b;
    }

    /// <summary>Waits until <paramref name="cond"/> holds (polling every 5 ms), at most 5 s.</summary>
    public static async Task Until(Func<bool> cond, int ms = 5000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!cond())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("condition not met");
            await Task.Delay(5);
        }
    }

    public void Dispose()
    {
        Clock.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        Worker.Dispose();
        T.Dispose();
    }
}
