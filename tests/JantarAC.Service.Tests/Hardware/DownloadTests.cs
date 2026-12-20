using System.Text.Json;
using JantarAC.Service.Data;
using JantarAC.Service.Hardware;

namespace JantarAC.Service.Tests.Hardware;

public sealed class DownloadTests : IDisposable
{
    private readonly Rig _r = new();

    public void Dispose() => _r.Dispose();

    /// <summary>Section 16 "Card table" set plus a visitor card without a validity end. Returns nothing; RFIDs are fixed.</summary>
    private void SeedCards()
    {
        var res = _r.Card("0001", 0x000100);                                   // resident card, ALL
        _r.Resident("Resident R", res);
        _r.Card("0002", 0x000050, access: "F_ONLY");                            // F_ONLY card
        _r.Card("0003", 0x000200, type: "TEMPORARY");                           // free visitor card
        var v1 = _r.Card("0004", 0x000010, type: "TEMPORARY");                  // open visit, departure given
        _r.Visit(v1, "Visitor V", "2026-12-19 18:00:00");
        var v2 = _r.Card("0005", 0x000300, type: "TEMPORARY");                  // open visit, no validity end
        _r.Visit(v2, "Worker W", null);
        var v3 = _r.Card("0006", 0x000400, type: "TEMPORARY");                  // visit already checked out
        _r.Checkout(_r.Visit(v3, "Gone G", "2026-12-19 18:00:00"));
    }

    private static string Rec(string head) => head + " 00 00" + string.Concat(Enumerable.Repeat(" 00", 13));

    [Fact]
    public void Card_table_bytes_match_section_3_for_each_controller()
    {
        SeedCards();
        using var c = _r.Open();
        var expected = new Dictionary<int, string[]>
        {
            [1] =
            [
                Rec("00 00 10 01 80 00 00 35 93"),
                Rec("00 00 50 01 00 00 00 00 00"),
                Rec("00 01 00 01 00 00 00 00 00"),
                Rec("00 02 00 02 00 00 00 00 00"),
                Rec("00 03 00 01 80 00 00 C7 9E"),
                Rec("00 04 00 02 00 00 00 00 00"),
            ],
            [2] =
            [
                Rec("00 00 10 01 80 00 00 35 93"),
                Rec("00 00 50 02 00 00 00 00 00"),
                Rec("00 01 00 01 00 00 00 00 00"),
                Rec("00 02 00 02 00 00 00 00 00"),
                Rec("00 03 00 01 80 00 00 C7 9E"),
                Rec("00 04 00 02 00 00 00 00 00"),
            ],
            [3] =
            [
                Rec("00 00 10 01 80 00 00 35 93"),
                Rec("00 00 50 01 00 00 00 00 00"),
                Rec("00 01 00 01 00 00 00 00 00"),
                Rec("00 02 00 02 00 00 00 00 00"),
                Rec("00 03 00 01 80 00 00 C7 9E"),
                Rec("00 04 00 02 00 00 00 00 00"),
            ],
        };
        foreach (var (ctrl, recs) in expected)
        {
            var rows = CardRepo.Records(c, null, ctrl);
            Assert.Equal("2099-12-30", rows.Single(x => x.Number == 0x000300).Expiry);
            var table = CardService.BuildCardTable(rows);
            Assert.Equal(recs.Length * 24, table.Length);
            for (int i = 0; i < recs.Length; i++)
                Assert.Equal(recs[i], Fake.Hex(table.AsSpan(i * 24, 24)));

            var chunks = CardService.Chunks(table);
            Assert.Equal([0, 96], chunks.Select(x => x.Offset));
            Assert.Equal([96, 48], chunks.Select(x => x.Data.Length));
            Assert.Equal(table, chunks.SelectMany(x => x.Data).ToArray());
        }
    }

    [Fact]
    public void Card_table_is_sorted_ascending_and_chunked_by_96_bytes()
    {
        var rows = new[] { 9, 3, 7, 1, 5 }.Select(n => new CardRecordRow { Number = n, GroupNo = 1 }).ToList();
        var table = CardService.BuildCardTable(rows);
        var numbers = Enumerable.Range(0, table.Length / 24).Select(i => table[i * 24 + 2]).ToList();
        Assert.Equal([1, 3, 5, 7, 9], numbers.Select(b => (int)b));

        Assert.Empty(CardService.Chunks([]));
        Assert.Equal([96], CardService.Chunks(new byte[96]).Select(x => x.Data.Length));
        Assert.Equal([96, 96, 24], CardService.Chunks(new byte[216]).Select(x => x.Data.Length));
    }

    private static List<(string Step, string? Payload)> Steps(int ctrl)
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "hw", $"ctrl{ctrl}.json"));
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("steps").EnumerateArray()
            .Select(s => (s.GetProperty("step").GetString()!, s.TryGetProperty("payload", out var p) ? p.GetString() : null))
            .ToList();
    }

    /// <summary>The expected frames of one controller: json steps, the card table chunks, then SetClock (checked apart).</summary>
    private static void AssertDownloadFrames(int ctrl, List<Frame> frames, byte[] table)
    {
        var steps = Steps(ctrl);
        Assert.Equal(28, steps.Count);
        var chunks = CardService.Chunks(table);
        int i = 0;
        foreach (var (step, payload) in steps)
        {
            switch (step)
            {
                case "card_table":
                    foreach (var (off, data) in chunks)
                    {
                        int a = 0x080000 + off;
                        Assert.Equal($"05 {a >> 16:X2} {(a >> 8) & 0xFF:X2} {a & 0xFF:X2} 00 {data.Length:X2} " + Fake.Hex(data), frames[i++].Hex);
                    }
                    break;
                case "set_clock":
                {
                    var f = frames[i++];
                    Assert.Equal(9, f.Payload.Length);
                    Assert.Equal("04 33", Fake.Hex(f.Payload.AsSpan(0, 2)));
                    var t = new DateTime(2000 + f.Payload[2], f.Payload[3], f.Payload[4], f.Payload[5], f.Payload[6], f.Payload[7]);
                    Assert.True(Math.Abs((DateTime.Now - t).TotalSeconds) < 10);
                    Assert.Equal((int)t.DayOfWeek, f.Payload[8]);
                    break;
                }
                default:
                    Assert.Equal(payload, frames[i++].Hex);
                    break;
            }
        }
        Assert.Equal(i, frames.Count);
    }

    [Fact]
    public async Task Full_download_sends_the_28_steps_in_order_and_clears_pending()
    {
        SeedCards();
        await _r.Start();
        foreach (var id in new long[] { 1, 2, 3 }) _r.SetPending(id, true);
        _r.Clear();

        Assert.Null(_r.Cards.StartDownload([1, 2, 3], Rig.Admin));
        await _r.Cards.DownloadTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();

        using (var c = _r.Open())
        {
            foreach (var ctrl in new[] { 1, 2, 3 })
                AssertDownloadFrames(ctrl, _r.Bus[ctrl].Frames, CardService.BuildCardTable(CardRepo.Records(c, null, ctrl)));
        }
        // One controller after the other.
        Assert.Equal(_r.Bus.Frames.Select(f => (int)f.Address).Order(), _r.Bus.Frames.Select(f => (int)f.Address));
        // The fake now holds the generated card table.
        Assert.Equal(6, _r.Bus[2].Cards().Count);
        Assert.Equal("00 00 50 02 00 00 00 00 00", Fake.Hex(_r.Bus[2].Cards()[1].AsSpan(0, 9)));

        foreach (var id in new long[] { 1, 2, 3 }) Assert.False(_r.Pending(id));
        Assert.Equal(["F gate", "L gate", "Key pickup"], _r.AuditRows("DOWNLOAD_START").Select(a => a.Place));
        var done = _r.AuditRows("DOWNLOAD_DONE");
        Assert.Equal(3, done.Count);
        Assert.All(done, a => Assert.Equal("6 cards", a.Details));
        Assert.All(done, a => Assert.Equal("admin", a.UserName));

        var msgs = _r.Messages<WsDownload>().Where(m => m.ControllerId == 1).ToList();
        var stepMsgs = msgs.Where(m => !m.Done).Select(m => m.Step).Distinct().ToList();
        Assert.Equal(Enumerable.Range(1, 28), stepMsgs);
        Assert.All(msgs, m => Assert.Equal(28, m.Steps));
        Assert.All(msgs, m => Assert.Null(m.Error));
        Assert.Equal(0, msgs.First(m => m.Step == 12).Percent);
        Assert.Equal(100, msgs.Last(m => m.Step == 13).Percent);
        var last = msgs.Last();
        Assert.True(last.Done);
        Assert.Equal(100, last.Percent);
        Assert.Single(msgs, m => m.Done);
        // Controllers page refreshed.
        Assert.Contains(_r.Messages<WsControllers>(), m => m.Controllers.All(x => !x.DownloadPending));
    }

    [Fact]
    public async Task Timeout_in_step_10_stops_that_controller_keeps_pending_and_continues_with_the_next()
    {
        SeedCards();
        await _r.Start();
        _r.SetPending(1, true);
        _r.SetPending(2, true);
        var step10 = Steps(1)[9].Payload!;
        _r.Bus[1].NoReplyWhen = f => f.Hex == step10;
        _r.Clear();

        Assert.Null(_r.Cards.StartDownload([1, 2], Rig.Admin));
        await _r.Cards.DownloadTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();

        var f1 = _r.Bus[1].Payloads;
        Assert.Equal(10, f1.Count);
        Assert.Equal(Steps(1).Take(10).Select(s => s.Payload), f1);
        Assert.True(_r.Pending(1));
        Assert.False(_r.Pending(2));
        Assert.Equal(29, _r.Bus[2].Frames.Count); // 27 steps with one frame each + the card table in 2 chunks

        var fail = Assert.Single(_r.AuditRows("DOWNLOAD_FAILED"));
        Assert.Equal("F gate", fail.Place);
        Assert.False(fail.Ok);
        Assert.Contains("step 10", fail.Details);
        Assert.Equal(["L gate"], _r.AuditRows("DOWNLOAD_DONE").Select(a => a.Place));

        var m1 = _r.Messages<WsDownload>().Where(m => m.ControllerId == 1).ToList();
        var end = m1.Last();
        Assert.True(end.Done);
        Assert.Equal("error.hw_timeout", end.Error);
        Assert.Equal(10, end.Step);
        Assert.Equal(Enumerable.Range(1, 9), m1.Where(m => !m.Done).Select(m => m.Step));
        Assert.Contains(_r.Lines, l => l.Level == 1 && l.Text.Contains("full download failed at step 10"));
    }

    [Fact]
    public async Task Second_request_while_queued_or_running_is_refused()
    {
        await _r.Start();
        using var gate = new ManualResetEventSlim(false);
        _ = _r.Worker.Enqueue(Priority.Door, "block", _ => gate.Wait(TimeSpan.FromSeconds(10)));

        Assert.Null(_r.Cards.StartDownload([3], Rig.Admin));
        Assert.Equal("error.download_running", _r.Cards.StartDownload([1], Rig.Admin));
        Assert.Equal("error.download_running", _r.Cards.StartDownload([], Rig.Admin));
        gate.Set();
        await _r.Cards.DownloadTask!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(_r.Cards.StartDownload([1], Rig.Admin));
        await _r.Cards.DownloadTask!.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Empty_list_downloads_the_enabled_pending_controllers_only()
    {
        await _r.Start();
        _r.SetPending(1, true);
        _r.SetPending(2, false);
        _r.SetPending(3, true);
        _r.Clear();

        Assert.Null(_r.Cards.StartDownload([], Rig.Admin));
        await _r.Cards.DownloadTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();

        Assert.Equal(27, _r.Bus[1].Frames.Count); // no cards: the card table step sends nothing
        Assert.Empty(_r.Bus[2].Frames);
        Assert.Equal(27, _r.Bus[3].Frames.Count);
        Assert.False(_r.Pending(1));
        Assert.False(_r.Pending(3));
        Assert.Equal(["F gate", "Key pickup"], _r.AuditRows("DOWNLOAD_DONE").Select(a => a.Place));
        Assert.All(_r.AuditRows("DOWNLOAD_DONE"), a => Assert.Equal("0 cards", a.Details));
    }

    [Fact]
    public async Task Unknown_or_disabled_controller_is_refused_and_nothing_is_sent()
    {
        await _r.Start();
        _r.SetEnabled(2, false);
        _r.SetPending(2, true);
        _r.Clear();

        Assert.Equal("error.not_found", _r.Cards.StartDownload([9], Rig.Admin));
        Assert.Equal("error.controller_disabled", _r.Cards.StartDownload([1, 2], Rig.Admin));
        Assert.Null(_r.Cards.StartDownload([], Rig.Admin)); // the disabled pending controller is not offered
        if (_r.Cards.DownloadTask is { } t) await t.WaitAsync(TimeSpan.FromSeconds(10));
        await _r.Idle();
        Assert.Empty(_r.Bus.Frames);
        Assert.Empty(_r.AuditRows("DOWNLOAD_START"));
    }
}
