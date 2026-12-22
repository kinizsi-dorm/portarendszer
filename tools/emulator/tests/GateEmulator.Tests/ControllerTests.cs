using System.Text.Json;

namespace GateEmulator.Tests;

public class ControllerTests
{
    private const int Card = 15863936; // F21080
    private static readonly Reader FIn = Reader.All[0], FOut = Reader.All[1], LIn = Reader.All[2], Key = Reader.All[4];

    private DateTime _now = new(2026, 12, 22, 14, 0, 0);
    private readonly List<string> _log = [];
    private readonly Controller _f;

    public ControllerTests() => _f = Make(1);

    private Controller Make(int address) => new(address, "ctrl " + address, _log.Add, () => _now);

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    /// <summary>Reply data without hdr, addr, chk and len; empty for ACK.</summary>
    private static byte[] Send(Controller c, string payload)
    {
        var reply = c.Handle(new Request(0xE1, (byte)c.Address, Bytes(payload)))!;
        Assert.Equal(0xE1, reply[0]);
        Assert.Equal(c.Address, reply[1]);
        if (reply.Length == 3)
        {
            Assert.Equal(0xFC, reply[2]);
            return [];
        }
        Assert.Equal(reply.Length - 4, reply[3]);
        return reply[4..];
    }

    /// <summary>Card record as the server writes it: RFID F21080, group, flags, expiry.</summary>
    private static void Store(Controller c, string group, string flags = "00", string expiry = "00 00") =>
        Send(c, $"05 08 00 00 00 18 F2 10 80 {group} {flags} 00 00 {expiry} " + string.Concat(Enumerable.Repeat("00 ", 15)));

    // ---- frames ----

    [Fact]
    public void Every_captured_request_is_parsed_from_one_stream()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText("jantar_test_vectors.json"));
        var parser = new RequestParser();
        int count = 0;
        foreach (var r in doc.RootElement.GetProperty("requests").EnumerateArray())
        {
            Request? found = null;
            foreach (byte b in Bytes(r.GetProperty("wire").GetString()!))
            {
                Assert.Null(found);
                found = parser.Add(b);
            }
            Assert.NotNull(found);
            Assert.Equal(Bytes(r.GetProperty("hdr").GetString()!)[0], found.Hdr);
            Assert.Equal(r.GetProperty("addr").GetInt32(), found.Address);
            Assert.Equal(Bytes(r.GetProperty("payload").GetString()!), found.Payload);
            count++;
        }
        Assert.Equal(104, count);
    }

    [Theory]
    [InlineData("00 FF E1 CC E1 01 A0 00 06 06 02 80 10 00 20")] // noise before the frame
    [InlineData("CC E1 01 A0 00 06 06 02 CC E1 01 A0 00 06 06 02 80 10 00 20")] // cut frame, then a whole one
    [InlineData("CC E1 01 A1 00 06 06 02 80 10 00 20 CC E1 01 A0 00 06 06 02 80 10 00 20")] // bad checksum first
    public void Parser_finds_the_next_good_frame(string wire)
    {
        var parser = new RequestParser();
        var found = Bytes(wire).Select(parser.Add).Where(r => r != null).ToList();
        Assert.Equal(Bytes("06 02 80 10 00 20"), Assert.Single(found)!.Payload);
    }

    [Fact]
    public void Captured_event_times_are_packed_the_same_way()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText("jantar_test_vectors.json"));
        foreach (var e in doc.RootElement.GetProperty("events").EnumerateArray())
        {
            int I(string name) => e.GetProperty(name).GetInt32();
            var time = new DateTime(2026, I("month"), I("day"), I("hour"), I("minute"), I("second"));
            Assert.Equal(Bytes(e.GetProperty("record").GetString()!)[..4], Controller.PackTime(time, I("reader")));
        }
    }

    [Fact]
    public void Data_checksum_FC_is_sent_as_FD()
    {
        Send(_f, "05 02 00 00 00 01 FB");
        Assert.Equal(new byte[] { 0xE1, 1, 0xFD, 1, 0xFB }, _f.Handle(new Request(0xE1, 1, Bytes("06 02 00 00 00 01"))));
    }

    // ---- card decision ----

    [Fact]
    public void Card_that_was_not_sent_is_refused() => Assert.Equal(EventCode.CardX, _f.Touch(FIn, Card));

    [Theory]
    [InlineData("01", "00", "00 00", EventCode.Entry)]
    [InlineData("02", "00", "00 00", EventCode.Denied)]
    [InlineData("01", "80", "35 96", EventCode.Entry)]   // valid until today, 22 Dec 2026
    [InlineData("01", "80", "35 95", EventCode.Expired)] // valid until yesterday
    [InlineData("01", "80", "00 00", EventCode.Expired)] // expiry check without a valid date
    [InlineData("02", "80", "C7 9E", EventCode.Denied)]  // checked-out visitor card
    public void Decision_follows_the_stored_record(string group, string flags, string expiry, int expected)
    {
        Store(_f, group, flags, expiry);
        Assert.Equal(expected, _f.Touch(FIn, Card));
    }

    [Fact]
    public void Disabled_reader_refuses_and_the_other_reader_works()
    {
        Store(_f, "01");
        Send(_f, "05 02 80 40 00 02 01 08");
        Assert.Equal(EventCode.ReaderDisabled, _f.Touch(FIn, Card));
        Assert.Equal(EventCode.Exit, _f.Touch(FOut, Card));
        Send(_f, "05 02 80 40 00 02 01 07");
        Assert.Equal(EventCode.Entry, _f.Touch(FIn, Card));
    }

    [Fact]
    public void Same_direction_twice_is_a_path_error_on_a_gate_but_not_at_the_key_pickup()
    {
        Store(_f, "01");
        Assert.Equal(EventCode.Entry, _f.Touch(FIn, Card));
        Assert.Equal(EventCode.PathError, _f.Touch(FIn, Card));
        Assert.Equal(EventCode.Exit, _f.Touch(FOut, Card));
        Assert.Equal(EventCode.PathError, _f.Touch(FOut, Card));

        var key = Make(3);
        Store(key, "01");
        Assert.Equal(EventCode.Pass, key.Touch(Key, Card));
        Assert.Equal(EventCode.Pass, key.Touch(Key, Card));
    }

    [Fact]
    public void Inside_state_written_by_the_server_counts()
    {
        var l = Make(2);
        Store(l, "01");
        Send(l, "05 08 00 04 00 01 01");
        Assert.Equal(EventCode.PathError, l.Touch(LIn, Card));
    }

    [Fact]
    public void A_pass_cannot_be_forced()
    {
        Assert.Throws<ArgumentException>(() => _f.Touch(FIn, Card, EventCode.Entry));
        Store(_f, "01");
        Assert.Equal(EventCode.Expired, _f.Touch(FIn, Card, EventCode.Expired));
        Assert.Equal(Side.None, _f.Cards()[0].Side);
    }

    // ---- what the server sends ----

    [Fact]
    public void Check_in_write_changes_the_card_and_is_reported()
    {
        Store(_f, "02");
        Assert.Equal(Bytes("08 00 00"), Send(_f, "08 F2 10 80"));
        Send(_f, "05 08 00 03 00 06 01 80 00 00 35 97");
        Assert.Equal(Bytes("01 80 00 00 35 97"), Send(_f, "06 08 00 03 00 06"));
        Assert.Contains(_log, l => l.Contains($"card {Card} changed by the server: no access -> until 2026-12-23"));
        Assert.Contains(Card, _f.ChangedSince(_now));
        Assert.Equal(EventCode.Entry, _f.Touch(FIn, Card));
    }

    [Fact]
    public void Clear_empties_the_card_table()
    {
        Store(_f, "01");
        Send(_f, "03 02");
        Assert.Single(_f.Cards());
        Send(_f, "03 01");
        Assert.Empty(_f.Cards());
        Assert.Equal(Bytes("FF FF FF"), Send(_f, "08 F2 10 80"));
    }

    [Fact]
    public void Door_state_is_in_the_poll_header()
    {
        Send(_f, "05 02 80 40 00 02 01 01");
        Assert.Equal(Bytes("FC 00 01 00 00 00 00"), Send(_f, "07 60"));
        _now = _now.AddSeconds(1.1);
        Assert.Equal(Bytes("FC 00 00 00 00 00 00"), Send(_f, "07 60"));

        Send(_f, "05 02 80 40 00 02 02 02");
        Send(_f, "05 02 80 40 00 02 01 08");
        Assert.Equal(Bytes("FC 00 02 01 00 02 00"), Send(_f, "07 60"));
        Send(_f, "05 02 80 40 00 02 02 03");
        Assert.Equal(Bytes("FC 00 00 01 00 00 00"), Send(_f, "07 60"));
    }

    [Fact]
    public void Status_block_has_clock_model_and_last_card()
    {
        Send(_f, "04 33 1A 0C 12 10 2A 11 05"); // 2026-12-18 16:42:17
        _now = _now.AddSeconds(3);
        _f.Touch(FOut, Card);
        var s = Send(_f, "06 02 80 10 00 20");
        Assert.Equal(Controller.PackTime(new DateTime(2026, 12, 18, 16, 42, 20), 0), s[10..14]);
        Assert.Equal("POP7"u8.ToArray(), s[16..20]);
        Assert.Equal(Bytes("00 F2 10 80 02"), s[22..27]);
        Send(_f, "05 02 80 26 00 05 00 00 00 00 00");
        Assert.Equal(new byte[5], Send(_f, "06 02 80 10 00 20")[22..27]);
    }

    // ---- events ----

    [Fact]
    public void Events_are_repeated_until_confirmed_and_sent_8_at_a_time()
    {
        for (int i = 1; i <= 10; i++) _f.Touch(FIn, i);
        var first = Send(_f, "07 60");
        Assert.Equal(7 + 8 * 8, first.Length);
        Assert.Equal(first, Send(_f, "07 60"));
        var second = Send(_f, "07 50"); // confirms the first 8
        Assert.Equal(7 + 2 * 8, second.Length);
        Assert.Equal(9, second[7 + 7]);
        Assert.Equal(second, Send(_f, "07 50"));
        Assert.Equal(7, Send(_f, "07 40").Length);
        Assert.Equal(0, _f.View().WaitingEvents);
    }

    [Theory]
    [InlineData(EventCode.CardX, 0x88)]
    [InlineData(EventCode.Expired, 0x29)]
    [InlineData(EventCode.ReaderDisabled, 0x25)]
    public void Event_code_byte(int code, byte expected)
    {
        _f.Touch(FIn, Card, code);
        Assert.Equal(expected, Send(_f, "07 60")[7 + 4]);
    }

    [Fact]
    public void Offline_controller_does_not_answer_and_keeps_its_events()
    {
        _f.Online = false;
        _f.Touch(FIn, Card);
        Assert.Null(_f.Handle(new Request(0xE1, 1, Bytes("07 60"))));
        _f.Online = true;
        Assert.Equal(15, Send(_f, "07 60").Length);
    }

    [Fact]
    public void Card_code_file_is_read()
    {
        var codes = CardCodes.Parse(["code;rfid   ", "", "0123;15863936   ", "7;42", "x;1", "0009;0"]);
        Assert.Equal(new Dictionary<int, string> { [15863936] = "0123", [42] = "0007" }, codes);
    }
}
