using JantarAC.Service.Data;

namespace JantarAC.Service.Tests.Hardware;

public sealed class CheckInOutTests : IDisposable
{
    private const int Rfid = 0x0A0B0C;
    private readonly Rig _r = new();

    public void Dispose() => _r.Dispose();

    /// <summary>Card record of the visitor card at 080018 on every controller (group NONE, no flags).</summary>
    private void LoadCard(params int[] ctrls)
    {
        foreach (var c in ctrls)
            _r.Bus[c].LoadCards(Rig.Rec(0x000001), Rig.Rec(Rfid, 2), Rig.Rec(0xFFFFF0));
    }

    private static string[] Expected(string six) =>
    [
        "08 0A 0B 0C",
        "06 08 00 18 00 05",
        "05 08 00 1B 00 06 " + six,
        "06 08 00 1B 00 06",
    ];

    private async Task Run(Action queue)
    {
        queue();
        await _r.Idle();
    }

    [Fact]
    public async Task Check_in_without_departure_writes_01_80_00_00_C7_9E_to_controllers_3_2_1()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY");
        var visit = _r.Visit(card, "Worker W", null);
        LoadCard(1, 2, 3);
        await _r.Start();

        await Run(() => _r.Cards.QueueCheckIn(visit));

        var frames = _r.Bus.Frames;
        Assert.Equal([3, 3, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1], frames.Select(f => (int)f.Address));
        foreach (var c in new[] { 3, 2, 1 })
            Assert.Equal(Expected("01 80 00 00 C7 9E"), _r.Bus[c].Payloads);
        Assert.Equal("00 0A 0B 0C 01 80 00 00 C7 9E", Fake.Hex(_r.Bus[2].Read(0x080017, 10)));
        Assert.Empty(_r.AuditRows());

        // The full download gives the same record (v_card_records: expiry 2099-12-30).
        using var conn = _r.Open();
        var rec = CardRepo.Records(conn, null, 1).Single(x => x.Number == Rfid);
        Assert.Equal((1, 128, "2099-12-30"), (rec.GroupNo, rec.Flags, rec.Expiry));
    }

    [Fact]
    public async Task Check_in_with_departure_writes_its_date_and_the_group_of_each_controller()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY", access: "F_ONLY");
        var visit = _r.Visit(card, "Visitor V", "2026-12-19 18:00:00", "VISITOR");
        LoadCard(1, 2, 3);
        await _r.Start();

        await Run(() => _r.Cards.QueueCheckIn(visit));

        Assert.Equal(Expected("01 80 00 00 35 93"), _r.Bus[3].Payloads);
        Assert.Equal(Expected("02 80 00 00 35 93"), _r.Bus[2].Payloads);
        Assert.Equal(Expected("01 80 00 00 35 93"), _r.Bus[1].Payloads);
    }

    [Fact]
    public async Task Check_out_writes_NONE_with_C7_9E_to_controllers_3_2_1()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY");
        var visit = _r.Visit(card, "Visitor V", "2026-12-19 18:00:00", "VISITOR");
        _r.Checkout(visit);
        LoadCard(1, 2, 3);
        await _r.Start();

        await Run(() => _r.Cards.QueueCheckOut(visit));

        Assert.Equal([3, 3, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1], _r.Bus.Frames.Select(f => (int)f.Address));
        foreach (var c in new[] { 3, 2, 1 })
            Assert.Equal(Expected("02 80 00 00 C7 9E"), _r.Bus[c].Payloads);
        Assert.Empty(_r.AuditRows());
    }

    [Fact]
    public async Task Offline_controller_is_tried_once_logged_and_audited_and_the_others_are_written()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY");
        var visit = _r.Visit(card, "Worker W", null);
        LoadCard(1, 2, 3);
        await _r.Start();
        _r.Bus[2].Online = false;

        await Run(() => _r.Cards.QueueCheckIn(visit));

        Assert.Equal(["08 0A 0B 0C"], _r.Bus[2].Payloads);
        Assert.Equal(Expected("01 80 00 00 C7 9E"), _r.Bus[3].Payloads);
        Assert.Equal(Expected("01 80 00 00 C7 9E"), _r.Bus[1].Payloads);
        var a = Assert.Single(_r.AuditRows("HW_WRITE_FAILED"));
        Assert.Equal(("0100", Rfid, "Worker W", "L gate", false), (a.CardCode, a.CardNumber!.Value, a.Person, a.Place, a.Ok));
        Assert.Null(a.UserName);
        Assert.Contains(_r.Lines, l => l.Level == 1 && l.Text.StartsWith("ctrl 2 check-in"));
        using var conn = _r.Open();
        Assert.NotNull(VisitRepo.OpenByCard(conn, null, card)); // the visit stays saved
    }

    [Fact]
    public async Task Card_not_on_controller_is_logged_and_skipped()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY");
        var visit = _r.Visit(card, "Worker W", null);
        LoadCard(2, 3);
        await _r.Start();

        await Run(() => _r.Cards.QueueCheckIn(visit));

        Assert.Equal(["08 0A 0B 0C"], _r.Bus[1].Payloads);
        Assert.Contains(_r.Lines, l => l.Level == 1 && l.Text.Contains("card not on controller") && l.Text.StartsWith("ctrl 1"));
        Assert.Empty(_r.AuditRows());
        Assert.Equal(4, _r.Bus[2].Frames.Count);
    }

    [Fact]
    public async Task Record_mismatch_and_verify_failure_are_audited_without_retry()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY");
        var visit = _r.Visit(card, "Worker W", null);
        LoadCard(1, 2, 3);
        await _r.Start();
        _r.Bus[3].FindResult = _ => 0x080000;   // record of another card
        _r.Bus[2].IgnoreCardWrites = true;      // read-back differs

        await Run(() => _r.Cards.QueueCheckIn(visit));

        Assert.Equal(["08 0A 0B 0C", "06 08 00 00 00 05"], _r.Bus[3].Payloads);
        Assert.Equal(Expected("01 80 00 00 C7 9E"), _r.Bus[2].Payloads);
        Assert.Equal(Expected("01 80 00 00 C7 9E"), _r.Bus[1].Payloads);
        var rows = _r.AuditRows("HW_WRITE_FAILED");
        Assert.Equal(["Key pickup", "L gate"], rows.Select(a => a.Place));
        Assert.Contains("record mismatch", rows[0].Details);
        Assert.Equal("verify failed", rows[1].Details);
        Assert.Contains(_r.Lines, l => l.Level == 1 && l.Text.Contains("verify failed"));
    }

    [Fact]
    public async Task Disabled_controller_gets_no_check_in_frame()
    {
        var card = _r.Card("0100", Rfid, type: "TEMPORARY");
        var visit = _r.Visit(card, "Worker W", null);
        LoadCard(1, 2, 3);
        await _r.Start();
        _r.SetEnabled(2, false);
        _r.Clear();

        await Run(() => _r.Cards.QueueCheckIn(visit));

        Assert.Empty(_r.Bus[2].Frames);
        Assert.Equal([3, 3, 3, 3, 1, 1, 1, 1], _r.Bus.Frames.Select(f => (int)f.Address));
    }
}
