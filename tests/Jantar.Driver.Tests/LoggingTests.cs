using System.Text.RegularExpressions;

namespace Jantar.Driver.Tests;

public class LoggingTests
{
    private readonly FakeSerialLink _link = new();
    private readonly List<(int Level, string Message)> _lines = [];
    private readonly JantarClient _client;

    public LoggingTests()
    {
        _client = new JantarClient(_link, 0, 300, (level, message) => _lines.Add((level, message)),
            () => new DateTime(2026, 12, 19, 10, 0, 0));
    }

    /// <summary>What the service writes with log_level = <paramref name="logLevel"/>.</summary>
    private List<string> At(int logLevel) => _lines.Where(l => l.Level <= logLevel).Select(l => l.Message).ToList();

    [Fact]
    public void Level_3_logs_one_line_per_write()
    {
        _link.ReplyAck().ReplyAck();

        _client.WriteMemory(3, 0x08211B, Hex.Parse("01 80 00 00 35 93"));
        _client.ExecuteFunction(1, 1, DoorFunction.Pulse);

        var lines = At(3);
        Assert.Equal(2, lines.Count);
        Assert.Matches(@"^ctrl 3 WRITE 08211B 01 80 00 00 35 93 ACK \d+ ms$", lines[0]);
        Assert.Matches(@"^ctrl 1 FUNC 028040 01 01 ACK \d+ ms$", lines[1]);
    }

    [Fact]
    public void Level_3_logs_reads_and_finds_with_their_reply()
    {
        _link.ReplyData(Hex.Parse("F2 10 80 02 80")).ReplyData(Hex.Parse("08 21 18"));

        _client.ReadMemory(3, 0x082118, 5);
        _client.FindCard(3, 0xF21080);

        var lines = At(3);
        Assert.Equal(2, lines.Count);
        Assert.Matches(@"^ctrl 3 READ 082118 len 5 -> F2 10 80 02 80 \d+ ms$", lines[0]);
        Assert.Matches(@"^ctrl 3 FIND F21080 -> 08 21 18 \d+ ms$", lines[1]);
    }

    [Fact]
    public void Level_3_logs_nothing_for_empty_polls()
    {
        _link.ReplyAck().ReplyData(Hex.Parse("FC 00 01 00 00 01 00"));

        _client.GetEvents(1);
        _client.GetEvents(2);

        Assert.Empty(At(3));
        Assert.Equal(4, At(10).Count); // TX and RX of both polls
    }

    [Fact]
    public void Level_3_logs_a_poll_with_events()
    {
        _link.ReplyData(Hex.Parse("FC 00 00 00 00 00 00 64 A0 FA 62 02 F2 70 1F"));

        _client.GetEvents(1);

        Assert.Matches(@"^ctrl 1 POLL 60 -> FC 00 00 00 00 00 00 64 A0 FA 62 02 F2 70 1F \d+ ms$", Assert.Single(At(3)));
    }

    [Fact]
    public void Level_10_logs_the_raw_bytes_of_every_frame()
    {
        _link.ReplyAck().ReplyData(Hex.Parse("08 00 30"));

        _client.ExecuteFunction(2, 4, DoorFunction.Pulse);
        _client.FindCard(3, 5);

        var raw = _lines.Where(l => l.Level == 10).Select(l => l.Message).ToList();
        Assert.Equal(4, raw.Count);
        Assert.Equal("TX CC E1 02 B9 00 08 05 02 80 40 00 02 04 01", raw[0]);
        Assert.Matches(@"^RX E1 02 FC \d+ ms$", raw[1]);
        Assert.Equal("TX CC E2 03 F6 00 04 08 00 00 05", raw[2]);
        Assert.Matches(@"^RX E2 03 3B 03 08 00 30 \d+ ms$", raw[3]);
    }

    [Fact]
    public void Level_10_shows_CC_stuffing()
    {
        for (int i = 0; i < 13; i++)
            _link.ReplyAck();
        for (int i = 0; i < 13; i++)
            _client.ClearTable(1, 1);
        _lines.Clear();
        _link.ReplyAck();

        _client.ExecuteFunction(2, 4, DoorFunction.EnableReader);

        Assert.Equal("TX CC EE 02 CC CC 00 08 05 02 80 40 00 02 04 07", _lines.First(l => l.Level == 10).Message);
    }

    [Fact]
    public void Errors_are_logged_at_level_1_with_controller_and_command()
    {
        _link.NoReply();

        Assert.Throws<JantarTimeoutException>(() => _client.WriteMemory(3, 0x08211B, Hex.Parse("01 80 00 00 35 93")));

        var line = Assert.Single(At(3));
        Assert.Equal(1, _lines.Single(l => l.Message == line).Level);
        Assert.StartsWith("ctrl 3 WRITE 08211B 01 80 00 00 35 93 TIMEOUT: ", line);
        Assert.Contains(_lines, l => l.Level == 10 && Regex.IsMatch(l.Message, @"^RX \(nothing\) \d+ ms$"));
    }

    [Fact]
    public void Protocol_errors_of_typed_commands_are_logged_at_level_1()
    {
        _link.ReplyData(1, 2);

        Assert.Throws<JantarProtocolException>(() => _client.ReadMemory(1, 0x028010, 5));

        Assert.StartsWith("ctrl 1 READ 028010 len 5 PROTOCOL ERROR: ", Assert.Single(At(3)));
    }

    [Fact]
    public void An_event_with_an_invalid_time_is_logged_at_level_1_with_its_bytes()
    {
        _link.ReplyData(Hex.Parse("FC 00 00 00 00 00 00 00 00 00 02 01 F2 70 1F 64 A0 FA 62 02 F2 70 1F"));

        Assert.Equal(2, _client.GetEvents(1).Events.Count);

        Assert.Equal("ctrl 1 event with invalid time, taken with zero time: 00 00 00 02 01 F2 70 1F", Assert.Single(At(1)));
    }

    [Fact]
    public void A_failed_poll_is_logged_at_level_1()
    {
        _link.Reply(f => [Frames.Hdr(f), 2, 0xFC]);

        Assert.Throws<JantarProtocolException>(() => _client.GetEvents(1));

        Assert.StartsWith("ctrl 1 POLL 60 PROTOCOL ERROR: ", Assert.Single(At(1)));
    }
}
