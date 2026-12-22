using JantarAC.Service.Hardware;

namespace JantarAC.Service.Tests.Hardware;

public sealed class DoorTests : IDisposable
{
    private readonly Rig _r = new();
    private static readonly Actor Porta = new(null, "porta");

    public void Dispose() => _r.Dispose();

    private static string F(int door, int func) => $"05 02 80 40 00 02 {door:X2} {func:X2}";

    /// <summary>Runs one command and returns every frame sent on the bus (all controllers).</summary>
    private async Task<List<Frame>> Command(Func<string?> cmd)
    {
        _r.Clear();
        Assert.Null(cmd());
        await _r.Idle();
        return _r.Bus.Frames;
    }

    private static void AssertFrames(List<Frame> frames, int ctrl, params string[] payloads)
    {
        Assert.All(frames, f => Assert.Equal(ctrl, f.Address));
        Assert.Equal(payloads, frames.Select(f => f.Hex));
    }

    [Fact]
    public async Task Gate_commands_send_exactly_the_legacy_frames()
    {
        await _r.Start();

        var f = await Command(() => _r.Doors.GateOpen(1, Porta));
        AssertFrames(f, 1, F(1, 1), F(2, 1));
        Assert.Equal(14, f[0].Wire.Length); // CC hdr 01 chk 00 08 + payload (checksum checked by the fake)

        AssertFrames(await Command(() => _r.Doors.GateOpen(2, Porta)), 2, F(1, 1), F(2, 1), F(3, 1), F(4, 1));
        AssertFrames(await Command(() => _r.Doors.GateHold(1, true, Porta)), 1, F(1, 2), F(2, 2));
        AssertFrames(await Command(() => _r.Doors.GateHold(1, false, Porta)), 1, F(1, 3), F(2, 3));
        AssertFrames(await Command(() => _r.Doors.GateHold(2, true, Porta)), 2, F(1, 2), F(2, 2), F(3, 2), F(4, 2));
        AssertFrames(await Command(() => _r.Doors.GateHold(2, false, Porta)), 2, F(1, 3), F(2, 3), F(3, 3), F(4, 3));

        var audit = _r.AuditRows();
        Assert.Equal(["GATE_OPEN", "GATE_OPEN", "GATE_HOLD_ON", "GATE_HOLD_OFF", "GATE_HOLD_ON", "GATE_HOLD_OFF"], audit.Select(a => a.Action));
        Assert.Equal(["F gate", "L gate", "F gate", "F gate", "L gate", "L gate"], audit.Select(a => a.Place));
        Assert.All(audit, a => Assert.True(a.Ok));
        Assert.All(audit, a => Assert.Equal("porta", a.UserName));
    }

    [Fact]
    public async Task Reader_switches_write_only_that_readers_door()
    {
        await _r.Start();

        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(1, true, Porta)), 1, F(1, 8));  // F gate - IN
        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(2, true, Porta)), 1, F(2, 8));  // F gate - OUT
        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(3, true, Porta)), 2, F(2, 8));  // L gate - IN
        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(3, false, Porta)), 2, F(2, 7));
        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(4, true, Porta)), 2, F(1, 8));  // L gate - OUT
        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(5, true, Porta)), 3, F(1, 8));  // Key pickup
        AssertFrames(await Command(() => _r.Doors.ReaderDisabled(5, false, Porta)), 3, F(1, 7));

        var audit = _r.AuditRows();
        Assert.Equal(["READER_DISABLE", "READER_DISABLE", "READER_DISABLE", "READER_ENABLE", "READER_DISABLE", "READER_DISABLE", "READER_ENABLE"],
            audit.Select(a => a.Action));
        Assert.Equal(["F gate - IN", "F gate - OUT", "L gate - IN", "L gate - IN", "L gate - OUT", "Key pickup", "Key pickup"],
            audit.Select(a => a.Place));
    }

    [Fact]
    public async Task Switched_off_controller_and_unknown_ids_are_refused_and_nothing_is_sent()
    {
        await _r.Start();
        _r.SetEnabled(1, false);
        _r.SetEnabled(3, false);
        _r.Clear();

        Assert.Equal("error.controller_disabled", _r.Doors.GateOpen(1, Porta));
        Assert.Equal("error.controller_disabled", _r.Doors.GateHold(1, true, Porta));
        Assert.Equal("error.controller_disabled", _r.Doors.ReaderDisabled(2, true, Porta));
        Assert.Equal("error.controller_disabled", _r.Doors.ReaderDisabled(5, true, Porta));
        Assert.Equal("error.not_found", _r.Doors.GateOpen(3, Porta));
        Assert.Equal("error.not_found", _r.Doors.GateHold(0, true, Porta));
        Assert.Equal("error.not_found", _r.Doors.ReaderDisabled(99, true, Porta));
        await _r.Idle();

        Assert.Empty(_r.Bus.Frames);
        Assert.Empty(_r.AuditRows());

        // The doors message greys the switched-off rows.
        var d = _r.Doors.GetDoors();
        Assert.False(d.Gates.Single(g => g.ControllerId == 1).Enabled);
        Assert.True(d.Gates.Single(g => g.ControllerId == 2).Enabled);
        Assert.False(d.Readers.Single(x => x.ReaderId == 5).Enabled);
    }

    [Fact]
    public async Task A_failing_door_is_logged_the_others_are_written_and_one_audit_row_has_the_error()
    {
        await _r.Start();
        _r.Bus[2].NoReplyWhen = f => f.Hex == F(2, 2);

        var frames = await Command(() => _r.Doors.GateHold(2, true, Porta));

        AssertFrames(frames, 2, F(1, 2), F(2, 2), F(2, 2), F(2, 2), F(3, 2), F(4, 2)); // door 2: 3 attempts
        var a = Assert.Single(_r.AuditRows("GATE_HOLD_ON"));
        Assert.Equal(("GATE_HOLD_ON", "L gate", false), (a.Action, a.Place, a.Ok));
        Assert.Contains("door 2", a.Details);
        Assert.Single(_r.Lines, l => l.Level == 1 && l.Text.Contains("door 2 GATE_HOLD_ON failed"));
    }

    [Fact]
    public async Task A_door_that_answers_on_the_third_attempt_is_ok()
    {
        await _r.Start();
        int n = 0;
        _r.Bus[1].NoReplyWhen = f => f.Hex == F(1, 8) && ++n < 3;

        var frames = await Command(() => _r.Doors.ReaderDisabled(1, true, Porta));

        AssertFrames(frames, 1, F(1, 8), F(1, 8), F(1, 8));
        Assert.True(Assert.Single(_r.AuditRows()).Ok);
        Assert.Equal(0x01, _r.Bus[1].Disabled);
    }

    [Fact]
    public async Task A_command_without_COM1_sends_nothing_and_writes_one_failed_audit_row()
    {
        await _r.Start();
        _r.Bus.Broken = true;

        Assert.Empty(await Command(() => _r.Doors.GateOpen(1, Porta)));

        Assert.False(Assert.Single(_r.AuditRows("GATE_OPEN")).Ok);
        Assert.Single(_r.Lines, l => l.Text.Contains("door 1 GATE_OPEN failed"));
    }

    [Fact]
    public async Task Commands_run_before_waiting_lower_priority_jobs()
    {
        await _r.Start();
        using var gate = new ManualResetEventSlim(false);
        using var running = new ManualResetEventSlim(false);
        _ = _r.Worker.Enqueue(Priority.Download, "block", _ =>
        {
            running.Set();
            gate.Wait(TimeSpan.FromSeconds(10));
        });
        Assert.True(running.Wait(TimeSpan.FromSeconds(10)));
        _ = _r.Worker.QueueClockSync();
        Assert.Null(_r.Doors.GateOpen(1, Porta));
        gate.Set();
        await _r.Idle();

        Assert.Equal([F(1, 1), F(2, 1)], _r.Bus.Frames.Take(2).Select(f => f.Hex));
        Assert.All(_r.Bus.Frames.Skip(2), f => Assert.StartsWith("04 33", f.Hex));
    }
}
