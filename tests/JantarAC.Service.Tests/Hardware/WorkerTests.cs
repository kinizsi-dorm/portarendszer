using JantarAC.Service.Data;
using JantarAC.Service.Hardware;

namespace JantarAC.Service.Tests.Hardware;

public sealed class WorkerTests
{
    private static async Task Poll(Rig r, int ctrl)
    {
        await r.Worker.PollNow(ctrl).WaitAsync(TimeSpan.FromSeconds(10));
        await r.Idle();
    }

    [Fact]
    public async Task Startup_opens_COM1_syncs_the_clocks_then_reads_each_status()
    {
        using var r = new Rig();
        await r.Start(clear: false);

        var f = r.Bus.Frames;
        Assert.Equal([1, 2, 3, 1, 2, 3], f.Select(x => (int)x.Address));
        Assert.All(f.Take(3), x => Assert.StartsWith("04 33", x.Hex));
        Assert.All(f.Skip(3), x => Assert.Equal("06 02 80 10 00 20", x.Hex));
        Assert.True(r.Worker.ComOk);
        Assert.Equal(1, r.Bus.OpenCount);
        Assert.All(new[] { 1, 2, 3 }, a => Assert.True(r.Worker.GetLive(a).Online));
        Assert.Equal(["COM_OPEN", "CONTROLLER_ONLINE", "CONTROLLER_ONLINE", "CONTROLLER_ONLINE"], r.AuditRows().Select(a => a.Action));
        Assert.Equal("COM1", r.AuditRows()[0].Place);
        Assert.Equal(["F gate", "L gate", "Key pickup"], r.AuditRows("CONTROLLER_ONLINE").Select(a => a.Place));
    }

    [Fact]
    public async Task Controller_goes_offline_after_3_failed_requests_in_a_row_and_back_online()
    {
        using var r = new Rig();
        await r.Start();
        r.Bus[2].Online = false;

        await Poll(r, 2);
        await Poll(r, 2);
        Assert.True(r.Worker.GetLive(2).Online);
        // The third failure in a row comes from another job: counted per controller across jobs.
        Assert.Null(r.Doors.GateOpen(2, Rig.Admin));
        await r.Idle();

        Assert.False(r.Worker.GetLive(2).Online);
        Assert.True(r.Worker.GetLive(1).Online);
        var off = Assert.Single(r.AuditRows("CONTROLLER_OFFLINE"));
        Assert.Equal("L gate", off.Place);
        Assert.Contains(r.Lines, l => l.Level == 1 && l.Text == "ctrl 2 (L gate) OFFLINE");
        var msg = r.Messages<WsControllers>().Last();
        Assert.True(msg.ComOk);
        Assert.False(msg.Controllers.Single(c => c.Id == 2).Online);
        Assert.True(msg.Controllers.Single(c => c.Id == 1).Online);

        await Poll(r, 2); // still failing: no new change
        Assert.Single(r.AuditRows("CONTROLLER_OFFLINE"));

        r.Bus[2].Online = true;
        await Poll(r, 2);
        Assert.True(r.Worker.GetLive(2).Online);
        Assert.Single(r.AuditRows("CONTROLLER_ONLINE"));
        Assert.True(r.Messages<WsControllers>().Last().Controllers.Single(c => c.Id == 2).Online);
        Assert.NotNull(r.Worker.GetLive(2).LastReply);
    }

    [Fact]
    public async Task A_good_reply_resets_the_failure_count()
    {
        using var r = new Rig();
        await r.Start();
        r.Bus[1].Online = false;
        await Poll(r, 1);
        await Poll(r, 1);
        r.Bus[1].Online = true;
        await Poll(r, 1);
        r.Bus[1].Online = false;
        await Poll(r, 1);
        await Poll(r, 1);
        Assert.True(r.Worker.GetLive(1).Online);
        Assert.Empty(r.AuditRows("CONTROLLER_OFFLINE"));
    }

    [Fact]
    public async Task Idle_polling_is_round_robin_and_an_offline_controller_waits_its_interval()
    {
        using var r = new Rig();
        await r.Start();

        r.Worker.AutoPoll = true;
        await Rig.Until(() => r.Bus.Frames.Count >= 9);
        r.Worker.AutoPoll = false;
        await r.Idle();
        var order = r.Bus.Frames.Take(9).Select(f => (int)f.Address).ToList();
        int first = order[0];
        Assert.Equal(Enumerable.Range(0, 9).Select(i => (first - 1 + i) % 3 + 1), order);
        Assert.All(r.Bus.Frames, f => Assert.Equal(0x07, f.Command));

        // Controller 2 OFFLINE (5 s interval): not polled in the next half second, the others are.
        r.Bus[2].Online = false;
        for (int i = 0; i < 3; i++) await Poll(r, 2);
        Assert.False(r.Worker.GetLive(2).Online);
        r.Clear();
        r.Worker.AutoPoll = true;
        await Task.Delay(500);
        r.Worker.AutoPoll = false;
        await r.Idle();
        Assert.Empty(r.Bus[2].Frames);
        Assert.True(r.Bus[1].Frames.Count >= 5);
        Assert.True(r.Bus[3].Frames.Count >= 5);

        // With a short interval it is polled again and comes back.
        r.Worker.OfflinePollInterval = TimeSpan.FromMilliseconds(100);
        r.Bus[2].Online = true;
        r.Worker.AutoPoll = true;
        await Rig.Until(() => r.Worker.GetLive(2).Online);
        r.Worker.AutoPoll = false;
    }

    [Fact]
    public async Task COM1_loss_marks_all_offline_and_the_port_is_reopened()
    {
        using var r = new Rig();
        r.Worker.ReopenInterval = TimeSpan.FromMilliseconds(200);
        await r.Start();

        r.Bus.Broken = true;
        await Poll(r, 1);

        Assert.False(r.Worker.ComOk);
        Assert.False(r.Bus.IsOpen);
        Assert.All(new[] { 1, 2, 3 }, a => Assert.False(r.Worker.GetLive(a).Online));
        var lost = Assert.Single(r.AuditRows("COM_LOST"));
        Assert.Equal(("COM1", false), (lost.Place, lost.Ok));
        var msg = r.Messages<WsControllers>().Last();
        Assert.False(msg.ComOk);
        Assert.All(msg.Controllers, c => Assert.False(c.Online));
        Assert.Contains(r.Lines, l => l.Level == 1 && l.Text.StartsWith("COM1 lost"));

        // A command while COM1 is lost: nothing reaches the bus, the audit row has the error.
        r.Clear();
        Assert.Null(r.Doors.GateOpen(1, Rig.Admin));
        await r.Idle();
        Assert.Empty(r.Bus.Frames);
        var a = Assert.Single(r.AuditRows("GATE_OPEN"));
        Assert.False(a.Ok);
        Assert.Single(r.AuditRows("COM_LOST"));

        await Task.Delay(300); // a reopen attempt fails while the port is still gone
        Assert.False(r.Worker.ComOk);
        Assert.Single(r.AuditRows("COM_LOST"));

        r.Bus.Broken = false;
        // ComOk turns true first; the audit row and the message follow on the worker thread.
        await Rig.Until(() => r.Worker.ComOk && r.Messages<WsControllers>().LastOrDefault()?.ComOk == true);
        Assert.Single(r.AuditRows("COM_OPEN"));
        Assert.Equal(2, r.Bus.OpenCount);

        await Poll(r, 1);
        Assert.True(r.Worker.GetLive(1).Online);
    }

    [Fact]
    public async Task COM1_missing_at_start_is_reported_once_and_opened_later()
    {
        using var r = new Rig();
        r.Worker.ReopenInterval = TimeSpan.FromMilliseconds(100);
        r.Bus.Broken = true;
        await r.Start(clear: false);

        Assert.False(r.Worker.ComOk);
        Assert.Empty(r.Bus.Frames);
        await Task.Delay(250);
        Assert.Single(r.AuditRows("COM_LOST"));

        r.Bus.Broken = false;
        await Rig.Until(() => r.Worker.ComOk && r.Messages<WsControllers>().LastOrDefault()?.ComOk == true);
        Assert.Single(r.AuditRows("COM_OPEN"));
    }

    [Fact]
    public async Task A_job_that_throws_is_logged_and_the_worker_goes_on()
    {
        using var r = new Rig();
        await r.Start();

        var bad = r.Worker.Enqueue(Priority.Door, "bad job", _ => throw new InvalidOperationException("boom"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bad.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains(r.Lines, l => l.Level == 1 && l.Text.Contains("bad job") && l.Text.Contains("boom"));

        Assert.Null(r.Doors.GateOpen(1, Rig.Admin));
        await r.Idle();
        Assert.Equal(2, r.Bus[1].Frames.Count);
    }

    [Fact]
    public async Task Disabled_controller_gets_no_frame_at_all()
    {
        using var r = new Rig();
        using (var c = r.Open())
        {
            ControllerRepo.SetEnabled(c, null, 2, false);
            ControllerRepo.SetPending(c, null, 2, true);
        }
        r.Card("0007", 0x123456);
        var visitCard = r.Card("0100", 0x0A0B0C, type: "TEMPORARY");
        var visit = r.Visit(visitCard, "Worker W", null);
        foreach (var a in new[] { 1, 3 }) r.Bus[a].LoadCards(Rig.Rec(0x123456), Rig.Rec(0x0A0B0C, 2));
        r.Clock.ClockInterval = TimeSpan.FromMilliseconds(30);
        r.Clock.StatusInterval = TimeSpan.FromMilliseconds(30);

        await r.Start(clear: false);                                  // startup clock + status
        await r.Clock.StartAsync(CancellationToken.None);             // periodic clock + status
        r.Worker.AutoPoll = true;                                      // idle polling
        r.Bus[1].AddEvent(DateTime.Now, 1, 1, 0x123456);              // anti-passback source
        r.Clock.SyncNow(Rig.Admin);                                    // manual clock sync
        r.Cards.QueueCheckIn(visit);                                   // check-in
        Assert.Equal("error.controller_disabled", r.Doors.GateOpen(2, Rig.Admin));
        Assert.Equal("error.controller_disabled", r.Doors.ReaderDisabled(3, true, Rig.Admin));
        Assert.Equal("error.controller_disabled", r.Cards.StartDownload([2], Rig.Admin));
        Assert.Null(r.Cards.StartDownload([], Rig.Admin));             // nothing pending among the enabled ones
        await Rig.Until(() => r.Bus[1].Frames.Count(f => f.Command == 0x04) >= 3 && r.Bus[1].QueuedEvents == 0);
        await Task.Delay(100);
        r.Worker.AutoPoll = false;
        await r.Clock.StopAsync(CancellationToken.None);
        await r.Idle();

        Assert.Empty(r.Bus[2].Frames);
        Assert.Contains(r.Bus[1].Frames, f => f.Command == 0x07);
        Assert.Contains(r.Bus[3].Frames, f => f.Command == 0x07);
        Assert.Contains(r.Bus[3].Frames, f => f.Hex == "05 08 00 03 00 06 01 80 00 00 C7 9E");
        Assert.Single(r.AuditRows("CLOCK_SYNC"));
        using (var c = r.Open())
            Assert.Empty(CardRepo.Records(c, null, 2));

        // Switched back on: polled again.
        r.SetEnabled(2, true);
        await Poll(r, 2);
        Assert.Equal(["07 60"], r.Bus[2].Payloads);
    }

    [Fact]
    public async Task Sync_now_sets_the_clock_of_each_enabled_controller_and_writes_CLOCK_SYNC()
    {
        using var r = new Rig();
        await r.Start();
        r.Clock.SyncNow(Rig.Admin);
        await r.Idle();

        Assert.Equal([1, 2, 3], r.Bus.Frames.Select(f => (int)f.Address));
        Assert.All(r.Bus.Frames, f => Assert.StartsWith("04 33", f.Hex));
        Assert.NotNull(r.Bus[2].ClockSetTo);
        Assert.True(Math.Abs((r.Bus[2].ClockSetTo!.Value - DateTime.Now).TotalSeconds) < 10);
        var a = Assert.Single(r.AuditRows());
        Assert.Equal(("CLOCK_SYNC", "admin"), (a.Action, a.UserName));
    }

    [Fact]
    public async Task Clock_failure_is_logged_only()
    {
        using var r = new Rig();
        await r.Start();
        r.Bus[1].Online = false;
        await r.Worker.QueueClockSync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([1, 2, 3], r.Bus.Frames.Select(f => (int)f.Address));
        Assert.Contains(r.Lines, l => l.Level == 1 && l.Text.Contains("ctrl 1 clock sync failed"));
        Assert.Empty(r.AuditRows());
    }

    [Fact]
    public async Task Log_level_3_writes_one_line_per_write_and_none_per_empty_poll()
    {
        using var r = new Rig(logLevel: 3);
        await r.Start();

        await Poll(r, 1);
        await Poll(r, 2);
        Assert.DoesNotContain(r.Lines, l => l.Text.Contains("POLL"));
        Assert.DoesNotContain(r.Lines, l => l.Text.StartsWith("TX") || l.Text.StartsWith("RX"));

        r.Clear();
        Assert.Null(r.Doors.GateOpen(2, Rig.Admin));
        await r.Idle();
        var writes = r.Lines.Where(l => l.Text.StartsWith("ctrl 2 FUNC 028040")).ToList();
        Assert.Equal(4, writes.Count);
        Assert.All(writes, l => Assert.Equal(3, l.Level));
        Assert.Matches(@"^ctrl 2 FUNC 028040 01 01 ACK \d+ ms$", writes[0].Text);
        Assert.Contains(r.Lines, l => l.Text.StartsWith("job start: GATE_OPEN"));
        Assert.Contains(r.Lines, l => l.Text.StartsWith("job end: GATE_OPEN"));

        // A poll with events: one line for the frame, one for the decoded batch.
        r.Clear();
        r.Bus[3].AddEvent(DateTime.Now.AddMinutes(-5), 1, 3, 0x000001);
        await Poll(r, 3);
        Assert.Single(r.Lines, l => l.Text.StartsWith("ctrl 3 POLL"));
        Assert.Single(r.Lines, l => l.Text.StartsWith("ctrl 3 events (1)"));
    }

    [Fact]
    public async Task Log_level_10_writes_the_raw_bytes_of_every_frame()
    {
        using var r = new Rig(logLevel: 10);
        await r.Start();

        await Poll(r, 1);
        var frame = Assert.Single(r.Bus.Frames);
        Assert.Contains(r.Lines, l => l.Level == 10 && l.Text == "TX " + Fake.Hex(frame.Wire));
        Assert.Contains(r.Lines, l => l.Level == 10 && l.Text.StartsWith("RX " + Fake.Hex([frame.Wire[1], 0x01])));
    }

    [Fact]
    public async Task Log_level_1_has_no_command_lines()
    {
        using var r = new Rig(logLevel: 1);
        await r.Start();
        Assert.Null(r.Doors.GateOpen(1, Rig.Admin));
        await r.Idle();
        Assert.DoesNotContain(r.Lines, l => l.Level > 1);
    }
}
