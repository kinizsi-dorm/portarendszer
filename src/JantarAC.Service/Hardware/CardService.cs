using System.Globalization;
using System.Text.Json;
using Jantar.Driver;
using JantarAC.Service.Data;
using JantarAC.Service.Web;

namespace JantarAC.Service.Hardware;

/// <summary>Check-in and check-out writes, card enrollment and full download (spec section 6).</summary>
public sealed class CardService(HardwareWorker worker, Db db, TechLog log, Audit audit, WsHub hub, AppConfig cfg)
{
    internal const int CardTableAddress = 0x080000;
    internal const int ChunkSize = 96;
    internal static readonly DateOnly NoEnd = new(2099, 12, 30);

    /// <summary>Steps of a full download (hw/ctrl{c}.json); used in messages before the file is read.</summary>
    internal const int StepCount = 28;

    /// <summary>Check-in / check-out write order (legacy).</summary>
    private static readonly int[] WriteOrder = [3, 2, 1];

    // =====================================================================
    // Check-in and check-out
    // =====================================================================

    /// <summary>Queues the check-in write of an already committed visit (controllers 3, 2, 1).</summary>
    public void QueueCheckIn(long visitId) =>
        _ = worker.Enqueue(Priority.CheckInOut, $"check-in visit {visitId}", cl => CardWrite(cl, visitId, true));

    /// <summary>Queues the check-out write of an already committed (closed) visit (controllers 3, 2, 1).</summary>
    public void QueueCheckOut(long visitId) =>
        _ = worker.Enqueue(Priority.CheckInOut, $"check-out visit {visitId}", cl => CardWrite(cl, visitId, false));

    private void CardWrite(JantarClient client, long visitId, bool checkIn)
    {
        var what = checkIn ? "check-in" : "check-out";
        VisitAdminRow? visit;
        CardRow? card;
        List<ControllerRow> ctrls;
        var groups = new Dictionary<long, int?>();
        using (var c = db.Open())
        {
            visit = VisitRepo.Get(c, null, visitId);
            card = visit?.CardId is { } cardId ? CardRepo.Get(c, null, cardId) : null;
            ctrls = ControllerRepo.All(c);
            if (card != null)
                foreach (var ct in ctrls)
                    groups[ct.Id] = AccessRepo.GroupNo(c, null, checkIn ? card.Access : "NONE", ct.Id);
        }
        if (visit == null || card == null)
        {
            log.Write(1, $"{what} visit {visitId}: visit or card not found, nothing written");
            return;
        }

        // Expiry: date part of the departure, or 2099-12-30 when there is none (check-out: always 2099-12-30).
        var expiry = NoEnd;
        if (checkIn && !string.IsNullOrEmpty(visit.Departure)
            && !DateOnly.TryParseExact(visit.Departure.Length >= 10 ? visit.Departure[..10] : visit.Departure,
                Data.Clock.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out expiry))
        {
            log.Write(1, $"{what} visit {visitId}: departure '{visit.Departure}' is not a date, nothing written");
            return;
        }
        ushort exp = ExpiryCodec.Encode(expiry);

        foreach (var address in WriteOrder)
        {
            var ctrl = ctrls.FirstOrDefault(r => r.Address == address);
            if (ctrl == null || !ctrl.Enabled) continue;
            var c = (byte)address;
            try
            {
                if (groups.GetValueOrDefault(ctrl.Id) is not { } group)
                    throw new InvalidOperationException($"no access group for {(checkIn ? card.Access : "NONE")} on controller {ctrl.Id}");
                byte[] six = [(byte)group, 0x80, 0x00, 0x00, (byte)(exp >> 8), (byte)exp];

                var addr = worker.Call(c, () => client.FindCard(c, card.Number));
                if (addr == null)
                {
                    log.Write(1, $"ctrl {c} {what} card {card.Code} ({card.Number:X6}): card not on controller");
                    continue;
                }
                var rec = worker.Call(c, () => client.ReadMemory(c, addr.Value, 5));
                if (!EventService.RfidMatches(rec, card.Number))
                {
                    Failed(ctrl, card, visit.Name, what, $"record mismatch at {addr.Value:X6}");
                    continue;
                }
                worker.Call(c, () => client.WriteMemory(c, addr.Value + 3, six));
                var back = worker.Call(c, () => client.ReadMemory(c, addr.Value + 3, 6));
                if (!back.AsSpan().SequenceEqual(six))
                    Failed(ctrl, card, visit.Name, what, "verify failed");
            }
            catch (Exception ex)
            {
                Failed(ctrl, card, visit.Name, what, ex.Message);
            }
        }
    }

    private void Failed(ControllerRow ctrl, CardRow card, string person, string what, string error)
    {
        log.Write(1, $"ctrl {ctrl.Address} {what} card {card.Code} ({card.Number:X6}): {error}");
        audit.Write(Actor.Service, "HW_WRITE_FAILED", card.Code, card.Number, person, ctrl.Name, error, ok: false);
    }

    // =====================================================================
    // Card enrollment
    // =====================================================================

    private readonly Lock _enrollLock = new();
    private EnrollSession? _enroll;

    /// <summary>Status read interval during enrollment (400 ms).</summary>
    internal TimeSpan EnrollInterval { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Enrollment timeout (30 s).</summary>
    internal TimeSpan EnrollTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The running enrollment loop (tests).</summary>
    internal Task? EnrollLoop { get; private set; }

    /// <summary>Starts a card read at a reader. Null when started, else error.enroll_running / error.not_found.</summary>
    public string? StartEnroll(long readerId, Actor by)
    {
        ReaderRow? reader;
        ControllerRow? ctrl;
        using (var c = db.Open())
        {
            reader = ReaderRepo.Get(c, null, readerId);
            ctrl = reader == null ? null : ControllerRepo.Get(c, null, reader.ControllerId);
        }
        lock (_enrollLock)
        {
            if (_enroll != null) return "error.enroll_running";
            if (reader == null || ctrl == null) return "error.not_found";
            if (!ctrl.Enabled) return "error.controller_disabled";
            var s = new EnrollSession((byte)reader.ControllerAddress, reader.Number, reader.Name, by);
            _enroll = s;
            log.Write(3, $"enrollment started at {reader.Name} (ctrl {s.Controller} reader {s.Reader})");
            var clear = worker.Enqueue(Priority.Enroll, "enroll clear last card", _ =>
            {
                if (s.Finished) return;
                ClearLastCard(s);
            });
            EnrollLoop = Task.Run(() => RunEnroll(s, clear));
            return null;
        }
    }

    /// <summary>Cancels a running card read (no-op when none runs).</summary>
    public void CancelEnroll()
    {
        EnrollSession? s;
        lock (_enrollLock) s = _enroll;
        if (s == null || !Finish(s)) return;
        s.Cancel.Cancel();
        log.Write(3, $"enrollment at {s.ReaderName} cancelled");
        _ = worker.Enqueue(Priority.Enroll, "enroll clear last card", _ => ClearLastCard(s));
        hub.Broadcast(new WsEnroll(null, null, "enroll.cancelled"));
    }

    private async Task RunEnroll(EnrollSession s, Task clear)
    {
        try { await clear; } catch (Exception) { /* logged in the job */ }
        var deadline = DateTime.UtcNow + EnrollTimeout;
        while (!s.Finished)
        {
            var wait = deadline - DateTime.UtcNow;
            if (wait <= TimeSpan.Zero) break;
            try { await Task.Delay(wait < EnrollInterval ? wait : EnrollInterval, s.Cancel.Token); }
            catch (OperationCanceledException) { return; }
            if (s.Finished || DateTime.UtcNow >= deadline) break;
            try
            {
                await worker.Enqueue(Priority.Enroll, "enroll status read", _ => EnrollRead(s));
            }
            catch (Exception) { /* logged in the job */ }
        }
        if (!Finish(s)) return;
        log.Write(1, $"enrollment at {s.ReaderName}: no card within {EnrollTimeout.TotalSeconds:0} s");
        _ = worker.Enqueue(Priority.Enroll, "enroll clear last card", _ => ClearLastCard(s));
        hub.Broadcast(new WsEnroll(null, null, "error.enroll_timeout"));
        audit.Write(s.By, "CARD_READ", place: s.ReaderName, details: "error.enroll_timeout", ok: false);
    }

    /// <summary>One status read; a card at the chosen reader ends the enrollment (ClearLastCard in the same job).</summary>
    private void EnrollRead(EnrollSession s)
    {
        if (s.Finished || !worker.IsEnabled(s.Controller)) return;
        var c = s.Controller;
        StatusBlock st;
        try
        {
            st = worker.Call(c, () => worker.Client.ReadStatus(c));
        }
        catch (Exception ex)
        {
            log.Write(1, $"ctrl {c} enrollment status read failed: {ex.Message}");
            return;
        }
        worker.ApplyStatus(c, st);
        if (st.LastCardRfid == 0 || st.LastCardReader != s.Reader) return;
        if (!Finish(s)) return;
        s.Cancel.Cancel();

        ClearLastCard(s);
        string? existing = null;
        try
        {
            using var conn = db.Open();
            existing = CardRepo.ByNumber(conn, null, st.LastCardRfid)?.Code;
        }
        catch (Exception ex)
        {
            log.Write(1, $"enrollment: card {st.LastCardRfid:X6} not looked up: {ex.Message}");
        }
        log.Write(3, $"enrollment at {s.ReaderName}: card {st.LastCardRfid:X6} = {st.LastCardRfid}, existing code {existing ?? "none"}");
        hub.Broadcast(new WsEnroll(st.LastCardRfid, existing, null));
        audit.Write(s.By, "CARD_READ", existing, st.LastCardRfid, place: s.ReaderName);
    }

    private void ClearLastCard(EnrollSession s)
    {
        var c = s.Controller;
        if (!worker.IsEnabled(c)) return;
        try
        {
            worker.Call(c, () => worker.Client.ClearLastCard(c));
        }
        catch (Exception ex)
        {
            log.Write(1, $"ctrl {c} enrollment clear last card failed: {ex.Message}");
        }
    }

    /// <summary>Marks the session finished; true for the first caller only. Frees the slot for a new enrollment.</summary>
    private bool Finish(EnrollSession s)
    {
        lock (_enrollLock)
        {
            if (s.Finished) return false;
            s.Finished = true;
            if (_enroll == s) _enroll = null;
            return true;
        }
    }

    private sealed class EnrollSession(byte controller, int reader, string readerName, Actor by)
    {
        public byte Controller { get; } = controller;
        public int Reader { get; } = reader;
        public string ReaderName { get; } = readerName;
        public Actor By { get; } = by;
        public CancellationTokenSource Cancel { get; } = new();
        public volatile bool Finished;
    }

    // =====================================================================
    // Full download
    // =====================================================================

    private readonly Lock _downloadLock = new();
    private bool _downloadRunning;

    /// <summary>The running download chain (tests).</summary>
    internal Task? DownloadTask { get; private set; }

    /// <summary>Starts a full download. Empty list = all enabled controllers with download pending.
    /// Null when queued (or nothing to do), else error.download_running / error.not_found / error.controller_disabled.</summary>
    public string? StartDownload(IReadOnlyList<long> controllerIds, Actor by)
    {
        lock (_downloadLock)
            if (_downloadRunning) return "error.download_running";

        List<ControllerRow> all;
        using (var c = db.Open())
            all = ControllerRepo.All(c);

        List<ControllerRow> targets;
        if (controllerIds.Count == 0)
        {
            targets = all.Where(r => r.Enabled && r.DownloadPending).ToList();
        }
        else
        {
            targets = [];
            foreach (var id in controllerIds.Distinct())
            {
                var row = all.FirstOrDefault(r => r.Id == id);
                if (row == null) return "error.not_found";
                if (!row.Enabled) return "error.controller_disabled";
                targets.Add(row);
            }
        }
        targets = targets.OrderBy(r => r.Id).ToList();

        lock (_downloadLock)
        {
            if (_downloadRunning) return "error.download_running";
            if (targets.Count == 0) return null;
            _downloadRunning = true;
            DownloadTask = Task.Run(() => RunDownloads(targets, by));
            return null;
        }
    }

    /// <summary>One job per controller, one after the other: the next is queued when the previous has ended.</summary>
    private async Task RunDownloads(List<ControllerRow> targets, Actor by)
    {
        try
        {
            foreach (var t in targets)
            {
                try
                {
                    await worker.Enqueue(Priority.Download, $"full download ctrl {t.Address}", cl => Download(cl, t.Id, by));
                }
                catch (Exception ex)
                {
                    log.Write(1, $"full download ctrl {t.Address}: {ex.Message}");
                }
            }
        }
        finally
        {
            lock (_downloadLock) _downloadRunning = false;
        }
    }

    private void Download(JantarClient client, long controllerId, Actor by)
    {
        ControllerRow? ctrl;
        using (var conn = db.Open())
            ctrl = ControllerRepo.Get(conn, null, controllerId);
        if (ctrl == null) return;
        var c = (byte)ctrl.Address;
        if (!ctrl.Enabled)
        {
            log.Write(1, $"ctrl {c} full download not sent: controller switched off");
            hub.Broadcast(new WsDownload(ctrl.Id, 0, StepCount, 0, true, "error.controller_disabled"));
            return;
        }

        audit.Write(by, "DOWNLOAD_START", place: ctrl.Name);
        log.Write(3, $"ctrl {c} full download start");

        int stepNo = 0;
        int steps = StepCount;
        int percent = 0;
        int cards = 0;
        try
        {
            // Everything is prepared before the first frame: a bad file or database sends nothing.
            var plan = LoadSteps(c);
            steps = plan.Count;
            byte[] table;
            using (var conn = db.Open())
            {
                var rows = CardRepo.Records(conn, null, c);
                cards = rows.Count;
                table = BuildCardTable(rows);
            }
            var chunks = Chunks(table);

            foreach (var step in plan)
            {
                stepNo++;
                switch (step.Type)
                {
                    case "clear":
                    case "write":
                    case "read":
                        log.Write(3, $"ctrl {c} download step {stepNo}/{steps} {step.Type}");
                        worker.Call(c, () => client.Execute(c, step.Payload));
                        break;
                    case "card_table":
                        log.Write(3, $"ctrl {c} download step {stepNo}/{steps} card table: {cards} cards, {chunks.Count} chunks");
                        for (int i = 0; i < chunks.Count; i++)
                        {
                            var (offset, chunk) = chunks[i];
                            worker.Call(c, () => client.WriteMemory(c, CardTableAddress + offset, chunk));
                            int p = (i + 1) * 100 / chunks.Count;
                            if (p != percent && i + 1 < chunks.Count)
                                hub.Broadcast(new WsDownload(ctrl.Id, stepNo, steps, p, false, null));
                            percent = p;
                        }
                        percent = 100;
                        break;
                    case "set_clock":
                        log.Write(3, $"ctrl {c} download step {stepNo}/{steps} set clock");
                        worker.Call(c, () => client.SetClock(c, DateTime.Now));
                        break;
                    default:
                        throw new InvalidDataException($"unknown step type '{step.Type}'");
                }
                hub.Broadcast(new WsDownload(ctrl.Id, stepNo, steps, percent, false, null));
            }
        }
        catch (Exception ex)
        {
            var key = ErrorKey(ex);
            log.Write(1, $"ctrl {c} full download failed at step {stepNo}: {ex.Message}");
            audit.Write(by, "DOWNLOAD_FAILED", place: ctrl.Name, details: $"step {stepNo}: {ex.Message}", ok: false);
            hub.Broadcast(new WsDownload(ctrl.Id, stepNo, steps, percent, true, key));
            return;
        }

        try
        {
            using var conn = db.Open();
            ControllerRepo.SetPending(conn, null, ctrl.Id, false);
        }
        catch (Exception ex)
        {
            log.Write(1, $"ctrl {c} full download sent, but download_pending not cleared: {ex.Message}");
        }
        log.Write(3, $"ctrl {c} full download done: {cards} cards");
        audit.Write(by, "DOWNLOAD_DONE", place: ctrl.Name, details: $"{cards} cards");
        hub.Broadcast(new WsDownload(ctrl.Id, steps, steps, 100, true, null));
        worker.ControllersChanged();
    }

    internal static string ErrorKey(Exception ex) => ex switch
    {
        JantarTimeoutException => "error.hw_timeout",
        JantarPortException => "error.hw_port",
        _ => "error.hw_protocol",
    };

    internal sealed record Step(string Type, byte[] Payload);

    /// <summary>The 28 steps of hw/ctrl{c}.json from the program folder.</summary>
    internal List<Step> LoadSteps(int address)
    {
        var file = Path.Combine(cfg.ProgramDir, "hw", $"ctrl{address}.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var list = new List<Step>();
        foreach (var s in doc.RootElement.GetProperty("steps").EnumerateArray())
        {
            var type = s.GetProperty("step").GetString() ?? "";
            var payload = s.TryGetProperty("payload", out var p) ? ParseHex(p.GetString() ?? "") : [];
            if (type is "clear" or "write" or "read" && payload.Length == 0)
                throw new InvalidDataException($"{file}: step {list.Count + 1} has no payload");
            list.Add(new Step(type, payload));
        }
        return list;
    }

    private static byte[] ParseHex(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries)
           .Select(h => byte.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
           .ToArray();

    /// <summary>24-byte records of v_card_records rows (already in ascending RFID order), concatenated.</summary>
    internal static byte[] BuildCardTable(IEnumerable<CardRecordRow> rows)
    {
        var ms = new MemoryStream();
        foreach (var r in rows.OrderBy(r => r.Number))
        {
            bool expiryCheck = (r.Flags & 0x80) != 0;
            DateOnly? expiry = expiryCheck
                ? DateOnly.ParseExact(r.Expiry ?? "2099-12-30", Data.Clock.DateFormat, CultureInfo.InvariantCulture)
                : null;
            ms.Write(new CardRecord(r.Number, (byte)r.GroupNo, expiryCheck, expiry).ToBytes());
        }
        return ms.ToArray();
    }

    /// <summary>96-byte chunks (4 records) with their offset; the last one shorter. No end marker.</summary>
    internal static List<(int Offset, byte[] Data)> Chunks(byte[] table)
    {
        var list = new List<(int, byte[])>();
        for (int off = 0; off < table.Length; off += ChunkSize)
            list.Add((off, table.AsSpan(off, Math.Min(ChunkSize, table.Length - off)).ToArray()));
        return list;
    }
}
