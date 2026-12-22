using Jantar.Driver;
using JantarAC.Service.Data;

namespace JantarAC.Service.Hardware;

/// <summary>Gate and reader commands (spec section 6, "Door and reader commands") and the live door state.</summary>
public sealed class DoorService(HardwareWorker worker, Db db, TechLog log, Audit audit)
{
    /// <summary>Doors written by a gate command, in this order (04_Door_Control_Findings.md, section 2).</summary>
    private static readonly IReadOnlyDictionary<long, byte[]> GateDoors = new Dictionary<long, byte[]>
    {
        [1] = [1, 2],
        [2] = [1, 2, 3, 4],
    };

    /// <summary>Attempts per door, as in the legacy program.</summary>
    private const int MaxAttempts = 3;

    /// <summary>Current state for GET /api/doors.</summary>
    public DoorsDto GetDoors() => worker.BuildDoors();

    /// <summary>The `doors` WebSocket message.</summary>
    public WsDoors DoorsMessage() => worker.DoorsMessage();

    /// <summary>One-time open of gate 1 (F) or 2 (L). Returns null when queued, else an error key
    /// (error.not_found, error.controller_disabled).</summary>
    public string? GateOpen(long controllerId, Actor by) => Gate(controllerId, DoorFunction.Pulse, "GATE_OPEN", by);

    /// <summary>Permanent open on (func 02) / off (func 03) of gate 1 or 2. Null when queued, else an error key.</summary>
    public string? GateHold(long controllerId, bool on, Actor by) =>
        Gate(controllerId, on ? DoorFunction.HoldOpen : DoorFunction.Normal, on ? "GATE_HOLD_ON" : "GATE_HOLD_OFF", by);

    /// <summary>Disable (func 08) / enable (func 07) one reader. Null when queued, else an error key.</summary>
    public string? ReaderDisabled(long readerId, bool disabled, Actor by)
    {
        ReaderRow? reader;
        ControllerRow? ctrl;
        using (var c = db.Open())
        {
            reader = ReaderRepo.Get(c, null, readerId);
            ctrl = reader == null ? null : ControllerRepo.Get(c, null, reader.ControllerId);
        }
        if (reader == null || ctrl == null) return "error.not_found";
        if (!ctrl.Enabled) return "error.controller_disabled";

        var f = disabled ? DoorFunction.DisableReader : DoorFunction.EnableReader;
        var action = disabled ? "READER_DISABLE" : "READER_ENABLE";
        Queue(ctrl, [(byte)reader.Number], f, action, reader.Name, by);
        return null;
    }

    private string? Gate(long controllerId, DoorFunction f, string action, Actor by)
    {
        if (!GateDoors.TryGetValue(controllerId, out var doors)) return "error.not_found";
        ControllerRow? ctrl;
        using (var c = db.Open())
            ctrl = ControllerRepo.Get(c, null, controllerId);
        if (ctrl == null) return "error.not_found";
        if (!ctrl.Enabled) return "error.controller_disabled";
        Queue(ctrl, doors, f, action, ctrl.Name, by);
        return null;
    }

    /// <summary>
    /// One priority-1 job: one function-register write per door in the given order, nothing before or after.
    /// A failed write is sent again, at most 3 attempts per door. A door that fails every time is logged
    /// and the remaining doors are still written; one audit row when the job ends.
    /// </summary>
    private void Queue(ControllerRow ctrl, byte[] doors, DoorFunction f, string action, string place, Actor by)
    {
        var c = (byte)ctrl.Address;
        _ = worker.Enqueue(Priority.Door, $"{action} ctrl {c} doors {string.Join(",", doors)}", _ =>
        {
            // Switched off between the API call and the job: nothing is sent.
            if (!worker.EnabledControllers().Any(r => r.Address == c))
            {
                log.Write(1, $"ctrl {c} {action} not sent: controller switched off");
                audit.Write(by, action, place: place, details: "error.controller_disabled", ok: false);
                return;
            }
            var errors = new List<string>();
            foreach (var door in doors)
            {
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        worker.Call(c, () => worker.Client.ExecuteFunction(c, door, f));
                        break;
                    }
                    catch (Exception ex)
                    {
                        // COM1 lost: nothing reaches the bus, another attempt is pointless.
                        if (attempt < MaxAttempts && ex is not JantarPortException) continue;
                        log.Write(1, $"ctrl {c} door {door} {action} failed: {ex.Message}");
                        errors.Add($"door {door}: {ex.Message}");
                        break;
                    }
                }
            }
            audit.Write(by, action, place: place,
                details: errors.Count == 0 ? null : string.Join("; ", errors), ok: errors.Count == 0);
        });
    }
}
