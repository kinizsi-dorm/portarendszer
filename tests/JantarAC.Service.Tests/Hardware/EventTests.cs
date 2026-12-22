using Dapper;
using JantarAC.Service.Hardware;

namespace JantarAC.Service.Tests.Hardware;

public sealed class EventTests : IDisposable
{
    private readonly Rig _r = new();

    public void Dispose() => _r.Dispose();

    /// <summary>Now, whole seconds (the packed time has no milliseconds).</summary>
    private static DateTime Now()
    {
        var n = DateTime.Now;
        return n.AddTicks(-(n.Ticks % TimeSpan.TicksPerSecond));
    }

    private long EventCount()
    {
        using var c = _r.Open();
        return c.ExecuteScalar<long>("SELECT COUNT(*) FROM events");
    }

    private async Task Poll(int ctrl)
    {
        await _r.Worker.PollNow(ctrl).WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();
    }

    [Fact]
    public async Task Three_events_are_stored_once_with_snapshots_and_confirmed_after_the_commit()
    {
        var resCard = _r.Card("0001", 0x00ABCD);
        _r.Resident("Res A", resCard);
        var visCard = _r.Card("0002", 0x00BEEF, type: "TEMPORARY");
        _r.Visit(visCard, "Visitor V", null);
        await _r.Start();

        var t = Now().AddMinutes(-5); // old: stored, not propagated
        _r.Bus[1].AddEvent(t, 1, 1, 0x00ABCD);
        _r.Bus[1].AddEvent(t.AddSeconds(1), 2, 2, 0x00BEEF);
        _r.Bus[1].AddEvent(t.AddSeconds(2), 1, 13, 0x123456);

        await Poll(1);
        await Poll(1);

        Assert.Equal(["07 60", "07 50"], _r.Bus[1].Payloads);
        Assert.Equal(3, EventCount());
        using (var c = _r.Open())
        {
            var rows = c.Query<StoredEvent>(
                "SELECT ctrl, reader, code, card_number AS CardNumber, card_code AS CardCode, name, " +
                "resident_id AS ResidentId, visit_id AS VisitId FROM events ORDER BY time").ToList();
            Assert.Equal(new StoredEvent { Ctrl = 1, Reader = 1, Code = 1, CardNumber = 0x00ABCD, CardCode = "0001", Name = "Res A", ResidentId = rows[0].ResidentId }, rows[0]);
            Assert.NotNull(rows[0].ResidentId);
            Assert.Equal(("0002", "Visitor V"), (rows[1].CardCode, rows[1].Name));
            Assert.NotNull(rows[1].VisitId);
            Assert.Equal((13L, (string?)null, (string?)null), (rows[2].Code, rows[2].CardCode, rows[2].Name));
            Assert.Equal(JantarAC.Service.Data.Clock.Format(t), c.ExecuteScalar<string>("SELECT MIN(time) FROM events"));
        }

        var pushed = _r.Messages<WsEvent>();
        Assert.Equal(3, pushed.Count);
        Assert.Equal("F gate - IN", pushed[0].Event.ReaderName);
        Assert.Equal("Res A", pushed[0].Event.Name);
        // Old events: no anti-passback frames.
        Assert.Empty(_r.Bus[2].Frames);
        // One level-3 line for the batch.
        Assert.Single(_r.Lines, l => l.Level == 3 && l.Text.StartsWith("ctrl 1 events (3)"));

        // The same events again (a lost confirm): ignored, not pushed again, confirmed.
        _r.Clear();
        _r.Bus[1].AddEvent(t, 1, 1, 0x00ABCD);
        await Poll(1);
        await Poll(1);
        Assert.Equal(3, EventCount());
        Assert.Empty(_r.Messages<WsEvent>());
        Assert.Equal(["07 60", "07 50"], _r.Bus[1].Payloads);
    }

    [Fact]
    public async Task Insert_failure_does_not_confirm_and_the_same_events_are_stored_on_the_next_poll()
    {
        await _r.Start();
        using (var c = _r.Open())
            c.Execute("CREATE TRIGGER fail_events BEFORE INSERT ON events BEGIN SELECT RAISE(ABORT, 'disk full'); END;");

        var t = Now().AddMinutes(-5);
        _r.Bus[1].AddEvent(t, 1, 1, 0x000001);
        _r.Bus[1].AddEvent(t.AddSeconds(1), 1, 1, 0x000002);
        _r.Bus[1].AddEvent(t.AddSeconds(2), 1, 1, 0x000003);

        await Poll(1);
        Assert.Equal(0, EventCount());
        Assert.Empty(_r.Messages<WsEvent>());
        Assert.Contains(_r.Lines, l => l.Level == 1 && l.Text.Contains("not confirmed"));

        await Poll(1); // still failing: the flags are not toggled, the controller repeats the batch
        Assert.Equal(0, EventCount());

        using (var c = _r.Open())
            c.Execute("DROP TRIGGER fail_events");
        await Poll(1);
        await Poll(1);

        Assert.Equal(["07 60", "07 60", "07 60", "07 50"], _r.Bus[1].Payloads);
        Assert.Equal(3, EventCount());
        Assert.Equal(3, _r.Messages<WsEvent>().Count);
        Assert.Equal(0, _r.Bus[1].QueuedEvents);
    }

    [Fact]
    public async Task An_event_with_an_invalid_time_is_stored_with_zero_time_and_the_next_events_arrive()
    {
        LoadApbCard(2, 0x123456, 0x82);
        await _r.Start();

        var t = Now().AddMinutes(-5);
        _r.Bus[1].AddRecord(Fake.Bytes("00 00 00 01 01 12 34 56")); // month 0, day 0, reader 1, entry
        _r.Bus[1].AddEvent(t, 1, 1, 0x00ABCD);
        await Poll(1);
        await Poll(1);

        Assert.Equal(["07 60", "07 50"], _r.Bus[1].Payloads); // confirmed
        Assert.Equal(0, _r.Bus[1].QueuedEvents);
        Assert.True(_r.Worker.GetLive(1).Online);
        using (var c = _r.Open())
            Assert.Equal(["1899-12-30 00:00:00", JantarAC.Service.Data.Clock.Format(t)], c.Query<string>("SELECT time FROM events ORDER BY id"));
        Assert.Equal(2, _r.Messages<WsEvent>().Count);
        Assert.Contains(_r.Lines, l => l.Level == 1 && l.Text.Contains("invalid time") && l.Text.EndsWith("00 00 00 01 01 12 34 56"));
        Assert.Empty(_r.Bus[2].Frames); // zero time is older than 60 s: no anti-passback
    }

    [Fact]
    public async Task Door_state_from_the_poll_header_sends_one_doors_message_per_change()
    {
        await _r.Start();
        _r.Bus[1].Relay = 0x01;
        _r.Bus[1].Held = 0x01; // reply data FC 00 01 00 00 01 00

        await Poll(1);
        var doors = Assert.Single(_r.Messages<WsDoors>());
        Assert.True(doors.Gates.Single(g => g.ControllerId == 1).HeldOpen);
        Assert.False(doors.Gates.Single(g => g.ControllerId == 2).HeldOpen);
        var dto = _r.Doors.GetDoors();
        Assert.True(dto.Gates.Single(g => g.ControllerId == 1).HeldOpen);
        Assert.All(dto.Readers, r => Assert.False(r.Disabled));
        Assert.Equal(new Jantar.Driver.DoorState(1, 0, 1), _r.Worker.GetDoorState(1));

        await Poll(1); // same reply again
        Assert.Single(_r.Messages<WsDoors>());

        // An ACK reply leaves the last known state.
        _r.Bus[1].AckEmptyPolls = true;
        _r.Bus[1].Held = 0;
        await Poll(1);
        Assert.Single(_r.Messages<WsDoors>());
        Assert.True(_r.Doors.GetDoors().Gates.Single(g => g.ControllerId == 1).HeldOpen);

        // Reader L gate - IN (controller 2 reader 2) disabled.
        _r.Bus[2].Disabled = 0x02;
        await Poll(2);
        Assert.Equal(2, _r.Messages<WsDoors>().Count);
        var readers = _r.Doors.GetDoors().Readers;
        Assert.True(readers.Single(x => x.ReaderId == 3).Disabled);
        Assert.Equal(1, readers.Count(x => x.Disabled));
    }

    [Fact]
    public async Task Status_read_updates_clock_model_and_door_state()
    {
        await _r.Start();
        Assert.Equal("POP7", _r.Worker.GetLive(1).Model);
        Assert.Equal("REG7", _r.Worker.GetLive(3).Model);
        Assert.NotNull(_r.Worker.GetLive(2).Clock);

        _r.Bus[3].Disabled = 0x01;
        await _r.Worker.QueueStatusRead().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["06 02 80 10 00 20"], _r.Bus[3].Payloads);
        Assert.Single(_r.Messages<WsDoors>());
        Assert.True(_r.Doors.GetDoors().Readers.Single(x => x.ReaderId == 5).Disabled);
    }

    private sealed record StoredEvent
    {
        public long Ctrl { get; init; }
        public long Reader { get; init; }
        public long Code { get; init; }
        public long CardNumber { get; init; }
        public string? CardCode { get; init; }
        public string? Name { get; init; }
        public long? ResidentId { get; init; }
        public long? VisitId { get; init; }
    }

    // ---- anti-passback ----

    private void LoadApbCard(int ctrl, int rfid, byte flags) =>
        _r.Bus[ctrl].LoadCards(Rig.Rec(0x000001), Rig.Rec(rfid, 1, flags), Rig.Rec(0xFFFFF0));

    [Fact]
    public async Task Entry_at_F_makes_exactly_find_read_and_one_byte_write_at_L()
    {
        _r.Card("0007", 0x123456);
        LoadApbCard(1, 0x123456, 0x80);
        LoadApbCard(2, 0x123456, 0x82); // expiry flag on, state "outside"
        LoadApbCard(3, 0x123456, 0x00);
        await _r.Start();

        _r.Bus[1].AddEvent(Now(), 1, 1, 0x123456);
        await Poll(1);

        Assert.Equal(["08 12 34 56", "06 08 00 18 00 05", "05 08 00 1C 00 01 81"], _r.Bus[2].Payloads);
        Assert.Empty(_r.Bus[3].Frames);
        Assert.Equal(["07 60"], _r.Bus[1].Payloads);
        Assert.Equal(0x81, _r.Bus[2].Read(0x08001C, 1)[0]);
        Assert.Empty(_r.AuditRows());
    }

    [Fact]
    public async Task Entry_with_a_button_number_in_the_code_byte_is_stored_as_1_and_propagated()
    {
        LoadApbCard(2, 0x123456, 0x82);
        await _r.Start();

        _r.Bus[1].AddEvent(Now(), 1, 0x99, 0x123456); // bit 7, button 3, code 1
        _r.Bus[1].AddEvent(Now(), 1, 0x98, 0x654321); // bit 7, button 3, code 0: CardX
        await Poll(1);

        using (var c = _r.Open())
            Assert.Equal([1L, 16L], c.Query<long>("SELECT code FROM events ORDER BY id"));
        Assert.Equal(["08 12 34 56", "06 08 00 18 00 05", "05 08 00 1C 00 01 81"], _r.Bus[2].Payloads);
    }

    [Fact]
    public async Task Exit_at_L_writes_state_2_at_F()
    {
        LoadApbCard(1, 0x123456, 0x81);
        await _r.Start();

        _r.Bus[2].AddEvent(Now().AddSeconds(-50), 1, 2, 0x123456);
        await Poll(2);

        Assert.Equal(["08 12 34 56", "06 08 00 18 00 05", "05 08 00 1C 00 01 82"], _r.Bus[1].Payloads);
        Assert.Empty(_r.Bus[3].Frames);
    }

    [Fact]
    public async Task No_propagation_for_old_events_denials_or_the_key_pickup()
    {
        LoadApbCard(1, 0x123456, 0x81);
        LoadApbCard(2, 0x123456, 0x81);
        await _r.Start();

        _r.Bus[1].AddEvent(Now().AddSeconds(-61), 1, 1, 0x123456); // too old
        _r.Bus[1].AddEvent(Now(), 1, 13, 0x123456);                // denied
        _r.Bus[1].AddEvent(Now(), 1, 14, 0x123456);                // path error
        _r.Bus[3].AddEvent(Now(), 1, 3, 0x123456);                 // key pickup (apb = 0)
        await Poll(1);
        await Poll(3);

        Assert.Equal(4, EventCount());
        Assert.Empty(_r.Bus[2].Frames);
        Assert.Equal(["07 60"], _r.Bus[1].Payloads);
    }

    [Fact]
    public async Task Card_not_found_skips_and_mismatch_or_failure_is_audited()
    {
        _r.Card("0007", 0x123456);
        await _r.Start();

        // Not on controller 2: only the find frame.
        _r.Bus[1].AddEvent(Now().AddSeconds(-10), 1, 1, 0x123456);
        await Poll(1);
        Assert.Equal(["08 12 34 56"], _r.Bus[2].Payloads);
        Assert.Empty(_r.AuditRows());
        Assert.Contains(_r.Lines, l => l.Text.Contains("not on controller"));

        // Record at the found address holds another card: no write, HW_WRITE_FAILED.
        _r.Clear();
        LoadApbCard(2, 0x123456, 0x82);
        _r.Bus[2].FindResult = _ => 0x080000;
        _r.Bus[1].AddEvent(Now().AddSeconds(-20), 1, 1, 0x123456);
        await Poll(1);
        Assert.Equal(["08 12 34 56", "06 08 00 00 00 05"], _r.Bus[2].Payloads);
        var a = Assert.Single(_r.AuditRows("HW_WRITE_FAILED"));
        Assert.Equal(("0007", 0x123456, "L gate", false), (a.CardCode, a.CardNumber!.Value, a.Place, a.Ok));
        Assert.Contains("mismatch", a.Details);

        // No reply: tried once, logged, audited, no retry.
        _r.Clear();
        _r.Bus[2].FindResult = null;
        _r.Bus[2].Online = false;
        _r.Bus[1].AddEvent(Now().AddSeconds(-30), 2, 2, 0x123456);
        await Poll(1);
        Assert.Equal(["08 12 34 56"], _r.Bus[2].Payloads);
        Assert.Equal(2, _r.AuditRows("HW_WRITE_FAILED").Count);
    }
}
