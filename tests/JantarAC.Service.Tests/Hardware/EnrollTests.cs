using JantarAC.Service.Hardware;

namespace JantarAC.Service.Tests.Hardware;

public sealed class EnrollTests : IDisposable
{
    private const string Clear = "05 02 80 26 00 05 00 00 00 00 00";
    private const string Status = "06 02 80 10 00 20";
    private readonly Rig _r = new();

    public EnrollTests()
    {
        _r.Cards.EnrollInterval = TimeSpan.FromMilliseconds(5);
        _r.Cards.EnrollTimeout = TimeSpan.FromSeconds(5);
    }

    public void Dispose() => _r.Dispose();

    private Task WaitForStatusRead(int ctrl) => Rig.Until(() => _r.Bus[ctrl].Payloads.Contains(Status));

    [Fact]
    public async Task Card_at_the_chosen_reader_returns_its_number()
    {
        await _r.Start();
        _r.Bus[3].SetLastCard(0x111111, 1); // an old read: cleared first

        Assert.Null(_r.Cards.StartEnroll(5, Rig.Admin));
        await WaitForStatusRead(3);
        _r.Bus[3].SetLastCard(0x0A3EC8, 1);
        await _r.Cards.EnrollLoop!.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();

        var m = Assert.Single(_r.Messages<WsEnroll>());
        Assert.Equal((671432, (string?)null, (string?)null), (m.CardNumber, m.ExistingCode, m.Error));
        var p = _r.Bus[3].Payloads;
        Assert.Equal(Clear, p[0]);
        Assert.Equal(Clear, p[^1]);
        Assert.All(p.Skip(1).SkipLast(1), x => Assert.Equal(Status, x));
        Assert.Empty(_r.Bus[1].Frames);
        Assert.Empty(_r.Bus[2].Frames);
        Assert.Equal(0, _r.Bus[3].Status[25]); // cleared

        var a = Assert.Single(_r.AuditRows("CARD_READ"));
        Assert.Equal((671432, "Key pickup", true, "admin"), (a.CardNumber!.Value, a.Place, a.Ok, a.UserName));

        // A new read may start once the last one ended.
        Assert.Null(_r.Cards.StartEnroll(5, Rig.Admin));
        _r.Cards.CancelEnroll();
    }

    [Fact]
    public async Task Existing_card_returns_its_code()
    {
        _r.Card("0042", 671432);
        await _r.Start();

        Assert.Null(_r.Cards.StartEnroll(3, Rig.Admin)); // L gate - IN = controller 2 reader 2
        await WaitForStatusRead(2);
        _r.Bus[2].SetLastCard(0x0A3EC8, 2);
        await _r.Cards.EnrollLoop!.WaitAsync(TimeSpan.FromSeconds(10));

        var m = Assert.Single(_r.Messages<WsEnroll>());
        Assert.Equal((671432, "0042"), (m.CardNumber, m.ExistingCode));
        Assert.Equal("0042", Assert.Single(_r.AuditRows("CARD_READ")).CardCode);
        Assert.Empty(_r.Bus[3].Frames);
    }

    [Fact]
    public async Task Other_reader_is_ignored_and_the_read_times_out()
    {
        _r.Cards.EnrollTimeout = TimeSpan.FromMilliseconds(300);
        await _r.Start();

        Assert.Null(_r.Cards.StartEnroll(5, Rig.Admin));
        await WaitForStatusRead(3);
        _r.Bus[3].SetLastCard(0x0A3EC8, 2);
        await _r.Cards.EnrollLoop!.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();

        var m = Assert.Single(_r.Messages<WsEnroll>());
        Assert.Equal(((int?)null, "error.enroll_timeout"), (m.CardNumber, m.Error));
        Assert.Equal(Clear, _r.Bus[3].Payloads[^1]);
        var a = Assert.Single(_r.AuditRows("CARD_READ"));
        Assert.Equal(("Key pickup", false), (a.Place, a.Ok));
        Assert.Null(a.CardNumber);
    }

    [Fact]
    public async Task Failed_reads_are_logged_and_the_loop_goes_on()
    {
        await _r.Start();
        int fails = 0;
        _r.Bus[3].NoReplyWhen = f => f.Hex == Status && Interlocked.Increment(ref fails) <= 2;

        Assert.Null(_r.Cards.StartEnroll(5, Rig.Admin));
        await Rig.Until(() => Volatile.Read(ref fails) >= 3);
        _r.Bus[3].SetLastCard(0x0A3EC8, 1);
        await _r.Cards.EnrollLoop!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(671432, Assert.Single(_r.Messages<WsEnroll>()).CardNumber);
        Assert.Equal(2, _r.Lines.Count(l => l.Level == 1 && l.Text.Contains("enrollment status read failed")));
    }

    [Fact]
    public async Task Second_request_is_refused_and_cancel_ends_the_read()
    {
        await _r.Start();

        Assert.Null(_r.Cards.StartEnroll(5, Rig.Admin));
        Assert.Equal("error.enroll_running", _r.Cards.StartEnroll(1, Rig.Admin));
        await WaitForStatusRead(3);

        _r.Cards.CancelEnroll();
        await _r.Cards.EnrollLoop!.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();

        var m = Assert.Single(_r.Messages<WsEnroll>());
        Assert.Equal("enroll.cancelled", m.Error);
        Assert.Equal(Clear, _r.Bus[3].Payloads[^1]);
        Assert.Empty(_r.AuditRows("CARD_READ"));
        _r.Clear();
        await Task.Delay(50);
        Assert.Empty(_r.Bus.Frames); // the loop stopped

        Assert.Equal("error.not_found", _r.Cards.StartEnroll(99, Rig.Admin));
        _r.SetEnabled(3, false);
        Assert.Equal("error.controller_disabled", _r.Cards.StartEnroll(5, Rig.Admin));
        Assert.Empty(_r.Bus.Frames);
    }
}
