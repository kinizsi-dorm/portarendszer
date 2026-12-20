using System.Diagnostics;
using Jantar.Driver;
using JantarAC.Service.Data;
using JantarAC.Service.Web;

namespace JantarAC.Service.Hardware;

/// <summary>The only caller of the driver: one thread, one priority queue, event polling when idle (spec section 6).</summary>
public sealed class HardwareWorker : IHostedService, IDisposable
{
    /// <summary>Priority of event polling (spec section 2); runs only when no other job waits.</summary>
    internal const int PollPriority = 7;

    private const int FailuresForOffline = 3;

    private readonly AppConfig _cfg;
    private readonly Db _db;
    private readonly TechLog _log;
    private readonly Audit _audit;
    private readonly WsHub _hub;
    private readonly ISerialLink _link;
    private readonly JantarClient _client;

    private readonly Lock _queueLock = new();
    private readonly PriorityQueue<Job, (int Priority, long Seq)> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private long _seq;

    private readonly Lock _stateLock = new();
    private readonly Live[] _live = [new(), new(), new(), new()]; // index = address 1-3
    private volatile IReadOnlyList<ControllerRow> _controllers = [];
    private volatile bool _comOk;
    private bool _comLostReported;

    private Thread? _thread;
    private volatile bool _stop;
    private int _roundRobin;
    private long _nextReopen;

    public HardwareWorker(AppConfig cfg, Db db, TechLog log, Audit audit, WsHub hub, ISerialLink link)
    {
        _cfg = cfg;
        _db = db;
        _log = log;
        _audit = audit;
        _hub = hub;
        _link = link;
        _client = new JantarClient(link, 0, 300, (level, message) => _log.Write(level, message));
        Events = new EventService(this, db, log, audit, hub);
    }

    // ---- internal settings (fixed values of spec section 13; tests shorten them) ----

    /// <summary>An OFFLINE controller is polled at most this often (5 s).</summary>
    internal TimeSpan OfflinePollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>COM1 reopen attempt interval while the port is lost (10 s).</summary>
    internal TimeSpan ReopenInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Idle event polling on/off. Always on in the service; tests switch it off and poll with <see cref="PollNow"/>.</summary>
    internal bool AutoPoll { get => _autoPoll; set => _autoPoll = value; }
    private volatile bool _autoPoll = true;

    /// <summary>Pause after each idle poll (none in the service: the legacy service polled back to back).</summary>
    internal TimeSpan PollPause { get; set; } = TimeSpan.Zero;

    internal EventService Events { get; }
    internal TechLog Log => _log;
    internal Audit Audit => _audit;
    internal WsHub Hub => _hub;
    internal Db Db => _db;
    internal AppConfig Config => _cfg;

    // ---- public surface ----

    /// <summary>False while COM1 cannot be opened or written.</summary>
    public bool ComOk => _comOk;

    /// <summary>Live state of controller <paramref name="id"/> (id = address).</summary>
    public ControllerLive GetLive(long id)
    {
        if (id < 1 || id > 3) return new ControllerLive(false, null, null, null);
        lock (_stateLock)
        {
            var l = _live[id];
            return new ControllerLive(l.Online == true, l.LastReply, l.Clock, l.Model);
        }
    }

    /// <summary>The `controllers` WebSocket message with the current state.</summary>
    public WsControllers ControllersMessage()
    {
        var rows = ReadControllers() ?? _controllers;
        var items = rows.Select(r =>
        {
            var live = GetLive(r.Address);
            return new WsControllerItem(r.Id, r.Enabled, live.Online, r.DownloadPending, live.LastReply);
        }).ToList();
        return new WsControllers(_comOk, items);
    }

    /// <summary>Call after a controller's Enabled switch or download_pending changed in the database:
    /// re-reads the controllers and broadcasts `controllers` (and `doors` when Enabled changed).</summary>
    public void ControllersChanged()
    {
        RefreshControllers();
        _hub.Broadcast(ControllersMessage());
        _hub.Broadcast(DoorsMessage());
    }

    /// <summary>Queues a job; the returned task completes when the job has run (or faults with its exception).</summary>
    public Task Enqueue(int priority, string name, Action<JantarClient> job)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_queueLock)
        {
            if (_stop)
            {
                tcs.SetCanceled();
                return tcs.Task;
            }
            _queue.Enqueue(new Job(name, priority, job, tcs), (priority, _seq++));
        }
        _signal.Set();
        return tcs.Task;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_thread != null) return Task.CompletedTask;
        RefreshControllers();
        // Startup step 4: clock sync of all enabled controllers, then a status read of each.
        _ = QueueClockSync();
        _ = QueueStatusRead();
        _thread = new Thread(Run) { IsBackground = true, Name = "HardwareWorker" };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Shutdown();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        Shutdown();
        _signal.Dispose();
    }

    // ---- jobs shared by several services ----

    /// <summary>One job: SetClock(c, DateTime.Now) for each enabled controller; a failure is logged only.</summary>
    internal Task QueueClockSync() => Enqueue(Priority.Clock, "clock sync", _ =>
    {
        foreach (var c in EnabledControllers())
        {
            var addr = (byte)c.Address;
            try
            {
                Call(addr, () => _client.SetClock(addr, DateTime.Now));
            }
            catch (Exception ex)
            {
                _log.Write(1, $"ctrl {addr} clock sync failed: {ex.Message}");
            }
        }
    });

    /// <summary>One job: ReadStatus of each enabled controller (clock, model, door state).</summary>
    internal Task QueueStatusRead() => Enqueue(Priority.Clock, "status read", _ =>
    {
        RefreshControllers();
        foreach (var c in EnabledControllers())
        {
            var addr = (byte)c.Address;
            try
            {
                var st = Call(addr, () => _client.ReadStatus(addr));
                ApplyStatus(addr, st);
            }
            catch (Exception ex)
            {
                _log.Write(1, $"ctrl {addr} status read failed: {ex.Message}");
            }
        }
    });

    /// <summary>Queues one event poll of a controller at polling priority (tests; the idle loop polls by itself).</summary>
    internal Task PollNow(int address) => Enqueue(PollPriority, "poll", _ =>
    {
        var row = _controllers.FirstOrDefault(r => r.Address == address && r.Enabled);
        if (row != null) PollController(row);
    });

    /// <summary>Completes when every job queued before it has run.</summary>
    internal Task Idle() => Enqueue(int.MaxValue, "idle", _ => { });

    internal void ApplyStatus(int address, StatusBlock st)
    {
        lock (_stateLock)
        {
            _live[address].Clock = Data.Clock.Format(st.ControllerClock);
            _live[address].Model = st.Model;
        }
        SetDoorState(address, new DoorState(st.RelayMask, st.DisabledMask, st.HeldOpenMask));
    }

    /// <summary>Stores the door state of a controller; broadcasts `doors` when any bit changed.</summary>
    internal void SetDoorState(int address, DoorState state)
    {
        if (address < 1 || address > 3) return;
        lock (_stateLock)
        {
            if (_live[address].Doors == state) return;
            _live[address].Doors = state;
        }
        _log.Write(3, $"ctrl {address} door state relay {state.RelayMask:X2} disabled {state.DisabledMask:X2} held {state.HeldOpenMask:X2}");
        _hub.Broadcast(DoorsMessage());
    }

    internal DoorState GetDoorState(int address)
    {
        if (address < 1 || address > 3) return new DoorState(0, 0, 0);
        lock (_stateLock) return _live[address].Doors;
    }

    /// <summary>GET /api/doors: gates 1 and 2 and the readers in use.</summary>
    internal DoorsDto BuildDoors()
    {
        IReadOnlyList<ControllerRow> ctrls;
        List<ReaderRow> readers;
        try
        {
            using var c = _db.Open();
            ctrls = ControllerRepo.All(c);
            readers = ReaderRepo.All(c);
        }
        catch (Exception ex)
        {
            _log.Write(1, $"doors state not read from the database: {ex.Message}");
            ctrls = _controllers;
            readers = [];
        }
        var gates = ctrls.Where(r => r.Id is 1 or 2)
            .Select(r => new GateState(r.Id, r.Enabled, GetDoorState(r.Address).HeldOpenMask != 0))
            .ToList();
        var rs = readers.Select(r =>
        {
            var ctrl = ctrls.FirstOrDefault(x => x.Id == r.ControllerId);
            bool disabled = r.Number is >= 1 and <= 8 && (GetDoorState(r.ControllerAddress).DisabledMask & (1 << (r.Number - 1))) != 0;
            return new ReaderState(r.Id, r.ControllerId, ctrl?.Enabled ?? false, disabled);
        }).ToList();
        return new DoorsDto(gates, rs);
    }

    internal WsDoors DoorsMessage()
    {
        var d = BuildDoors();
        return new WsDoors(d.Gates, d.Readers);
    }

    /// <summary>Enabled controllers from the database (fresh read; the cache when the database fails).</summary>
    internal IReadOnlyList<ControllerRow> EnabledControllers() =>
        (ReadControllers() ?? _controllers).Where(r => r.Enabled).OrderBy(r => r.Address).ToList();

    internal IReadOnlyList<ControllerRow> CachedControllers => _controllers;

    /// <summary>Enabled switch of a controller from the cache (refreshed by <see cref="ControllersChanged"/>).</summary>
    internal bool IsEnabled(int address) => _controllers.Any(r => r.Address == address && r.Enabled);

    internal void RefreshControllers()
    {
        var rows = ReadControllers();
        if (rows != null) _controllers = rows;
    }

    private List<ControllerRow>? ReadControllers()
    {
        try
        {
            using var c = _db.Open();
            return ControllerRepo.All(c);
        }
        catch (Exception ex)
        {
            _log.Write(1, $"controllers not read from the database: {ex.Message}");
            return null;
        }
    }

    // ---- online state tracking: every driver call of a job goes through Call ----

    /// <summary>
    /// Runs one driver request for controller <paramref name="address"/> and updates its online state:
    /// a good reply makes it ONLINE, 3 failed requests in a row (timeout, protocol) OFFLINE;
    /// a port error closes COM1. The exception is rethrown to the job.
    /// </summary>
    internal T Call<T>(byte address, Func<T> request)
    {
        if (!_comOk)
        {
            // COM1 is closed: nothing reaches the bus; the job sees a port error at once.
            var down = new JantarPortException($"{_cfg.PortName} unavailable");
            down.Data["counted"] = true;
            throw down;
        }
        try
        {
            var result = request();
            Good(address);
            return result;
        }
        catch (JantarPortException ex)
        {
            ex.Data["counted"] = true;
            PortLost(ex);
            throw;
        }
        catch (JantarException ex)
        {
            ex.Data["counted"] = true;
            Failed(address);
            throw;
        }
    }

    internal void Call(byte address, Action request) => Call(address, () =>
    {
        request();
        return 0;
    });

    internal JantarClient Client => _client;

    private void Good(int address)
    {
        if (address < 1 || address > 3) return;
        bool changed;
        lock (_stateLock)
        {
            var l = _live[address];
            l.Failures = 0;
            l.LastReply = Data.Clock.Now();
            changed = l.Online != true;
            l.Online = true;
        }
        if (changed) OnlineChanged(address, true);
    }

    private void Failed(int address)
    {
        if (address < 1 || address > 3) return;
        bool changed = false;
        lock (_stateLock)
        {
            var l = _live[address];
            l.Failures++;
            // ONLINE (or not yet known since the start) -> OFFLINE after 3 failed requests in a row.
            if (l.Online != false && l.Failures >= FailuresForOffline)
            {
                l.Online = false;
                changed = true;
            }
        }
        if (changed) OnlineChanged(address, false);
    }

    private void OnlineChanged(int address, bool online)
    {
        var name = ControllerName(address);
        _log.Write(1, $"ctrl {address} ({name}) {(online ? "ONLINE" : "OFFLINE")}");
        _audit.Write(Actor.Service, online ? "CONTROLLER_ONLINE" : "CONTROLLER_OFFLINE", place: name);
        _hub.Broadcast(ControllersMessage());
    }

    internal string ControllerName(int address) =>
        _controllers.FirstOrDefault(r => r.Address == address)?.Name ?? $"Controller {address}";

    /// <summary>COM1 lost: close the port, all controllers OFFLINE, reopen every 10 s.</summary>
    private void PortLost(JantarPortException ex)
    {
        if (!_comOk) return; // already closed and reported
        _comOk = false;
        try { _link.Close(); } catch (Exception) { /* already gone */ }
        lock (_stateLock)
        {
            for (int a = 1; a <= 3; a++)
            {
                _live[a].Online = false;
                _live[a].Failures = 0;
            }
        }
        _nextReopen = Environment.TickCount64 + (long)ReopenInterval.TotalMilliseconds;
        _comLostReported = true;
        _log.Write(1, $"{_cfg.PortName} lost: {ex.Message}; all controllers OFFLINE");
        _audit.Write(Actor.Service, "COM_LOST", place: _cfg.PortName, details: ex.Message, ok: false);
        _hub.Broadcast(ControllersMessage());
    }

    private void OpenPort()
    {
        try
        {
            _link.Open();
            _comOk = true;
            _comLostReported = false;
            _log.Write(1, $"{_cfg.PortName} opened");
            _audit.Write(Actor.Service, "COM_OPEN", place: _cfg.PortName);
            _hub.Broadcast(ControllersMessage());
        }
        catch (Exception ex)
        {
            _nextReopen = Environment.TickCount64 + (long)ReopenInterval.TotalMilliseconds;
            if (_comLostReported)
            {
                _log.Write(3, $"{_cfg.PortName} still unavailable: {ex.Message}");
                return;
            }
            _comOk = false;
            _comLostReported = true;
            _log.Write(1, $"{_cfg.PortName} cannot be opened: {ex.Message}");
            _audit.Write(Actor.Service, "COM_LOST", place: _cfg.PortName, details: ex.Message, ok: false);
            _hub.Broadcast(ControllersMessage());
        }
    }

    // ---- the worker thread ----

    private void Run()
    {
        OpenPort();
        while (!_stop)
        {
            try
            {
                if (!_comOk && Environment.TickCount64 >= _nextReopen)
                    OpenPort();

                var job = Dequeue();
                if (job != null)
                {
                    RunJob(job);
                    continue;
                }

                if (_comOk && AutoPoll && PickPoll() is { } row)
                {
                    PollController(row);
                    if (PollPause > TimeSpan.Zero) _signal.WaitOne(PollPause);
                    continue;
                }

                _signal.WaitOne(_comOk ? 20 : 50);
            }
            catch (Exception ex)
            {
                // Never let the worker die; the loop goes on.
                _log.Write(1, $"hardware worker error: {ex.Message}");
            }
        }
        CancelPending();
    }

    private Job? Dequeue()
    {
        lock (_queueLock)
            return _queue.TryDequeue(out var job, out _) ? job : null;
    }

    private void RunJob(Job job)
    {
        bool quiet = job.Priority == int.MaxValue;
        var watch = Stopwatch.StartNew();
        if (!quiet && job.Priority != PollPriority) _log.Write(3, $"job start: {job.Name} (priority {job.Priority})");
        try
        {
            job.Action(_client);
            if (!quiet && job.Priority != PollPriority) _log.Write(3, $"job end: {job.Name} {watch.ElapsedMilliseconds} ms");
            job.Done.TrySetResult();
        }
        catch (Exception ex)
        {
            if (ex is JantarPortException port && !port.Data.Contains("counted"))
                PortLost(port);
            _log.Write(1, $"job failed: {job.Name}: {ex.Message}");
            job.Done.TrySetException(ex);
        }
    }

    /// <summary>Next enabled controller round-robin 1, 2, 3; an OFFLINE one at most every 5 s.</summary>
    private ControllerRow? PickPoll()
    {
        var rows = _controllers;
        long now = Environment.TickCount64;
        for (int i = 0; i < 3; i++)
        {
            int address = _roundRobin % 3 + 1;
            _roundRobin = (_roundRobin + 1) % 3;
            var row = rows.FirstOrDefault(r => r.Address == address && r.Enabled);
            if (row == null) continue;
            lock (_stateLock)
            {
                var l = _live[address];
                if (l.Online == false && now - l.LastPollTick < (long)OfflinePollInterval.TotalMilliseconds) continue;
            }
            return row;
        }
        return null;
    }

    private void PollController(ControllerRow row)
    {
        lock (_stateLock) _live[row.Address].LastPollTick = Environment.TickCount64;
        try
        {
            Events.Poll(_client, row);
        }
        catch (JantarException)
        {
            // Logged by the driver (level 1); counted by Call.
        }
    }

    private void Shutdown()
    {
        lock (_queueLock) _stop = true;
        try { _signal.Set(); } catch (ObjectDisposedException) { return; }
        var t = _thread;
        if (t != null && t != Thread.CurrentThread)
            t.Join(TimeSpan.FromSeconds(10));
        _thread = null;
        CancelPending();
        try { _link.Close(); } catch (Exception) { /* ignore */ }
    }

    private void CancelPending()
    {
        lock (_queueLock)
        {
            while (_queue.TryDequeue(out var job, out _))
                job.Done.TrySetCanceled();
        }
    }

    private sealed record Job(string Name, int Priority, Action<JantarClient> Action, TaskCompletionSource Done);

    private sealed class Live
    {
        /// <summary>null = not known yet (since the service start), then ONLINE / OFFLINE.</summary>
        public bool? Online;
        public int Failures;
        public string? LastReply;
        public string? Clock;
        public string? Model;
        public DoorState Doors = new(0, 0, 0);
        public long LastPollTick = long.MinValue / 2;
    }
}
