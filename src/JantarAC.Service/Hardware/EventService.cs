using System.Text;
using Jantar.Driver;
using JantarAC.Service.Data;
using JantarAC.Service.Web;

namespace JantarAC.Service.Hardware;

/// <summary>
/// Stores polled events, resolves card to person, takes the door state from the poll reply header,
/// pushes events to the browser and queues anti-passback jobs (spec section 6, "Event processing").
/// Runs on the hardware worker thread only.
/// </summary>
internal sealed class EventService(HardwareWorker worker, Db db, TechLog log, Audit audit, WsHub hub)
{
    /// <summary>Anti-passback: maximum age of an event that is still propagated (60 s).</summary>
    internal TimeSpan ApbMaxAge { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>One poll of one controller: GetEvents, door state, store, confirm, push, anti-passback.</summary>
    public void Poll(JantarClient client, ControllerRow ctrl)
    {
        var c = (byte)ctrl.Address;
        var batch = worker.Call(c, () => client.GetEvents(c));

        // Door state: every data reply (n >= 0); an ACK (State null) leaves the last known state.
        if (batch.State != null)
            worker.SetDoorState(c, batch.State);

        if (batch.Events.Count == 0)
            return;

        log.Write(3, $"ctrl {c} events ({batch.Events.Count}): " + string.Join("; ", batch.Events.Select(Describe)));

        var inserted = new List<(long Id, EventRecord Event)>();
        try
        {
            using var conn = db.Open();
            using var tx = conn.BeginTransaction();
            foreach (var e in batch.Events)
            {
                var card = CardRepo.ByNumber(conn, tx, e.Rfid);
                var resident = card == null ? null : ResidentRepo.ByCardId(conn, tx, card.Id);
                var visit = card == null ? null : VisitRepo.OpenByCard(conn, tx, card.Id);
                var id = EventRepo.InsertIgnore(conn, tx, new NewEvent
                {
                    Time = Data.Clock.Format(e.Time),
                    Ctrl = c,
                    Reader = e.Reader,
                    Code = e.Code,
                    CardNumber = e.Rfid,
                    CardId = card?.Id,
                    ResidentId = resident?.Id,
                    VisitId = visit?.Id,
                    CardCode = card?.Code,
                    Name = resident?.Name ?? visit?.Name,
                });
                if (id != null) inserted.Add((id.Value, e));
            }
            tx.Commit();
        }
        catch (Exception ex)
        {
            // Not confirmed: the controller sends the same events again with the next poll.
            log.Write(1, $"ctrl {c} events not stored, not confirmed: {ex.Message}");
            return;
        }

        client.ConfirmEvents(c);

        foreach (var (id, _) in inserted)
        {
            try
            {
                using var conn = db.Open();
                var row = EventRepo.Get(conn, null, id);
                if (row != null) hub.Broadcast(new WsEvent(row));
            }
            catch (Exception ex)
            {
                log.Write(1, $"event {id} not pushed: {ex.Message}");
            }
        }

        if (!ctrl.Apb) return;
        var now = DateTime.Now;
        foreach (var (_, e) in inserted)
        {
            if (e.Code is not (1 or 2)) continue;
            if (now - e.Time > ApbMaxAge) continue;
            byte state = e.Code == 1 ? (byte)1 : (byte)2;
            int rfid = e.Rfid;
            _ = worker.Enqueue(Priority.AntiPassback, $"anti-passback card {rfid:X6} from ctrl {c}",
                cl => AntiPassback(cl, c, rfid, state));
        }
    }

    /// <summary>
    /// For every other enabled controller with apb = 1: FindCard, ReadMemory(addr, 5),
    /// WriteMemory(addr + 4, [(b4 AND FC) OR state]). Failures are logged and audited; no retry.
    /// </summary>
    internal void AntiPassback(JantarClient client, int source, int rfid, byte state)
    {
        CardRow? card = null;
        try
        {
            using var conn = db.Open();
            card = CardRepo.ByNumber(conn, null, rfid);
        }
        catch (Exception ex)
        {
            log.Write(1, $"anti-passback: card {rfid:X6} not read from the database: {ex.Message}");
        }

        foreach (var ctrl in worker.EnabledControllers().Where(r => r.Apb && r.Address != source))
        {
            var c = (byte)ctrl.Address;
            try
            {
                var addr = worker.Call(c, () => client.FindCard(c, rfid));
                if (addr == null)
                {
                    log.Write(1, $"ctrl {c} anti-passback: card {rfid:X6} not on controller");
                    continue;
                }
                var rec = worker.Call(c, () => client.ReadMemory(c, addr.Value, 5));
                if (!RfidMatches(rec, rfid))
                {
                    Fail(ctrl, card, rfid, $"record mismatch at {addr.Value:X6}");
                    continue;
                }
                byte b4 = (byte)((rec[4] & 0xFC) | state);
                worker.Call(c, () => client.WriteMemory(c, addr.Value + 4, [b4]));
            }
            catch (Exception ex)
            {
                Fail(ctrl, card, rfid, ex.Message);
            }
        }
    }

    private void Fail(ControllerRow ctrl, CardRow? card, int rfid, string error)
    {
        log.Write(1, $"ctrl {ctrl.Address} anti-passback write failed for card {rfid:X6}: {error}");
        audit.Write(Actor.Service, "HW_WRITE_FAILED", card?.Code, rfid, null, ctrl.Name, error, ok: false);
    }

    internal static bool RfidMatches(byte[] rec, int rfid) =>
        rec.Length >= 3 && rec[0] == (byte)(rfid >> 16) && rec[1] == (byte)(rfid >> 8) && rec[2] == (byte)rfid;

    private static string Describe(EventRecord e)
    {
        var sb = new StringBuilder();
        sb.Append(Data.Clock.Format(e.Time)).Append(" reader ").Append(e.Reader)
          .Append(" code ").Append(e.Code).Append(" card ").Append(e.Rfid.ToString("X6"));
        return sb.ToString();
    }
}
