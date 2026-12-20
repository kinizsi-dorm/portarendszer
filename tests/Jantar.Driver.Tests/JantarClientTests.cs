namespace Jantar.Driver.Tests;

public class JantarClientTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 10, 0, 0);
    private static readonly byte[] NoEventsHeader = Hex.Parse("FC 00 00 00 00 00 00");

    private readonly FakeSerialLink _link = new();
    private readonly JantarClient _client;

    public JantarClientTests()
    {
        _client = new JantarClient(_link, 0, 300, null, () => Now);
    }

    /// <summary>Sends ACKed requests until the next request carries <paramref name="hdr"/>, then forgets them.</summary>
    private void AdvanceTo(byte hdr)
    {
        int requestNumber = (hdr & 0x0F) == 0 ? 15 : hdr & 0x0F;
        for (int i = 1; i < requestNumber; i++)
        {
            _link.ReplyAck();
            _client.ClearTable(1, 1);
        }
        _link.Written.Clear();
    }

    private static byte[] EventData(params string[] records) =>
        [.. NoEventsHeader, .. records.SelectMany(Hex.Parse)];

    // ----- frames and replies -----

    [Fact]
    public void Ack_reply_returns_empty_data()
    {
        _link.ReplyAck();

        Assert.Empty(_client.Execute(1, Hex.Parse("03 03")));
    }

    [Fact]
    public void Data_reply_returns_its_data()
    {
        _link.ReplyData(0x01, 0x02, 0x03);

        Assert.Equal([1, 2, 3], _client.Execute(2, Hex.Parse("06 08 00 30 00 03")));
    }

    [Theory]
    [MemberData(nameof(Vectors.ReplyData), MemberType = typeof(Vectors))]
    public void Reply_vector_through_the_client(string requestPayload, string wire, string data)
    {
        byte[] w = Hex.Parse(wire);
        _link.Reply(frame =>
        {
            w[0] = Frames.Hdr(frame); // the client's own hdr; reply chk does not cover hdr
            return w;
        });

        byte[] result = _client.Execute(w[1], Hex.Parse(requestPayload));

        Assert.Equal(data, Hex.Format(result));
        Assert.Equal(requestPayload, Hex.Format(_link.Payloads.Single()));
    }

    [Fact]
    public void No_reply_is_a_timeout_without_retry()
    {
        _link.NoReply();

        Assert.Throws<JantarTimeoutException>(() => _client.Execute(1, Hex.Parse("03 03")));
        Assert.Single(_link.Written);
    }

    [Fact]
    public void Incomplete_reply_is_a_timeout()
    {
        _link.Reply(f => [Frames.Hdr(f), 1, 0x0A, 0x04, 0x00, 0x00]);

        Assert.Throws<JantarTimeoutException>(() => _client.Execute(1, Hex.Parse("06 08 00 30 00 04")));
    }

    [Fact]
    public void Read_timeouts_are_the_remaining_time_of_the_reply_window()
    {
        _link.ReplyData(1, 2, 3);

        _client.Execute(1, Hex.Parse("06 08 00 30 00 03"));

        Assert.Equal(7, _link.ReadTimeouts.Count);
        Assert.All(_link.ReadTimeouts, t => Assert.InRange(t.TotalMilliseconds, 0.001, 300));
    }

    [Fact]
    public void Wrong_checksum_is_a_protocol_error()
    {
        _link.Reply(f => [Frames.Hdr(f), 1, 0x00, 0x01, 0xFB]);

        Assert.Throws<JantarProtocolException>(() => _client.Execute(1, Hex.Parse("06 08 00 30 00 01")));
    }

    [Fact]
    public void Checksum_FD_is_accepted_for_FC()
    {
        _link.Reply(f => [Frames.Hdr(f), 1, 0xFD, 0x01, 0xFB]);

        Assert.Equal([0xFB], _client.Execute(1, Hex.Parse("06 08 00 30 00 01")));
    }

    [Fact]
    public void Wrong_hdr_is_a_protocol_error()
    {
        _link.Reply(f => [(byte)(Frames.Hdr(f) + 1), 1, 0xFC]);

        Assert.Throws<JantarProtocolException>(() => _client.Execute(1, Hex.Parse("03 03")));
    }

    [Fact]
    public void Wrong_addr_is_a_protocol_error()
    {
        _link.Reply(f => [Frames.Hdr(f), 2, 0xFC]);

        Assert.Throws<JantarProtocolException>(() => _client.Execute(1, Hex.Parse("03 03")));
    }

    [Fact]
    public void Len_C0_or_more_is_a_protocol_error()
    {
        _link.Reply(f => [Frames.Hdr(f), 1, 0xC0, 0xC0, .. new byte[0xC0]]);

        Assert.Throws<JantarProtocolException>(() => _client.Execute(1, Hex.Parse("06 08 00 30 00 04")));
    }

    [Fact]
    public void Port_error_propagates()
    {
        _link.FailWrites = true;

        Assert.Throws<JantarPortException>(() => _client.Execute(1, Hex.Parse("03 03")));
    }

    [Fact]
    public void Input_is_discarded_before_every_request()
    {
        _link.Inject(0xE5, 0x01, 0xFC);
        _link.ReplyAck().ReplyAck();

        _client.ClearTable(1, 3);
        _client.ClearTable(1, 1);

        Assert.Equal(2, _link.DiscardCount);
    }

    [Fact]
    public void Crypt_byte_applies_to_request_and_reply_checksums()
    {
        var client = new JantarClient(_link, 0x0F, 300, null, () => Now);
        _link.Reply(f => [Frames.Hdr(f), 1, 0x04 ^ 0x0F, 0x01, 0x03]);

        Assert.Equal([0x03], client.Execute(1, Hex.Parse("06 02 80 10 00 20")));
        Assert.Equal("CC E1 01 AF 00 06 06 02 80 10 00 20", Hex.Format(_link.Written[0]));
    }

    [Fact]
    public void Hdr_runs_E1_to_EE_then_E0_and_wraps()
    {
        for (int i = 0; i < 16; i++)
        {
            _link.ReplyAck();
            _client.ClearTable(1, 1);
        }

        Assert.Equal("E1 E2 E3 E4 E5 E6 E7 E8 E9 EA EB EC ED EE E0 E1", Hex.Format(_link.Written.Select(Frames.Hdr)));
    }

    // ----- typed commands -----

    [Fact]
    public void ClearTable_encodes_the_captured_frame()
    {
        AdvanceTo(0xED);
        _link.ReplyAck();

        _client.ClearTable(1, 3);

        Assert.Equal("CC ED 01 F6 00 02 03 03", Hex.Format(_link.Written.Single()));
    }

    [Fact]
    public void SetClock_encodes_the_captured_frame()
    {
        AdvanceTo(0xE6);
        _link.ReplyAck();

        _client.SetClock(1, new DateTime(2026, 12, 14, 18, 47, 35)); // Monday

        Assert.Equal("CC E6 01 C0 00 09 04 33 1A 0C 0E 12 2F 23 01", Hex.Format(_link.Written.Single()));
    }

    [Fact]
    public void SetClock_example_of_the_spec()
    {
        _link.ReplyAck();

        _client.SetClock(1, new DateTime(2026, 12, 18, 16, 42, 17)); // Friday

        Assert.Equal("04 33 1A 0C 12 10 2A 11 05", Hex.Format(_link.Payloads.Single()));
    }

    [Fact]
    public void SetClock_on_Sunday_sends_day_0()
    {
        _link.ReplyAck();

        _client.SetClock(1, new DateTime(2026, 12, 20, 0, 0, 0));

        Assert.Equal(0x00, _link.Payloads.Single()[^1]);
    }

    [Fact]
    public void WriteMemory_encodes_the_captured_frame()
    {
        AdvanceTo(0xEE);
        _link.ReplyAck();

        _client.WriteMemory(2, 0x082D7C, [0x01]);

        Assert.Equal("CC EE 02 AF 00 07 05 08 2D 7C 00 01 01", Hex.Format(_link.Written.Single()));
    }

    [Fact]
    public void ReadMemory_encodes_and_returns_the_data()
    {
        AdvanceTo(0xED);
        _link.ReplyData(Hex.Parse("8A DB F9 02 80"));

        byte[] data = _client.ReadMemory(2, 0x082D78, 5);

        Assert.Equal("CC ED 02 AD 00 06 06 08 2D 78 00 05", Hex.Format(_link.Written.Single()));
        Assert.Equal("8A DB F9 02 80", Hex.Format(data));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(72)]
    public void ReadMemory_length_outside_1_to_71_is_rejected(int length)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _client.ReadMemory(1, 0x080000, length));
        Assert.Empty(_link.Written);
    }

    [Fact]
    public void ReadMemory_of_71_bytes_is_allowed()
    {
        _link.ReplyData(new byte[71]);

        Assert.Equal(71, _client.ReadMemory(1, 0x080000, 71).Length);
    }

    [Fact]
    public void ReadMemory_with_wrong_data_length_is_a_protocol_error()
    {
        _link.ReplyData(1, 2, 3, 4);

        Assert.Throws<JantarProtocolException>(() => _client.ReadMemory(1, 0x080000, 5));
    }

    [Fact]
    public void ReadMemory_answered_with_ACK_is_a_protocol_error()
    {
        _link.ReplyAck();

        Assert.Throws<JantarProtocolException>(() => _client.ReadMemory(1, 0x080000, 5));
    }

    [Fact]
    public void FindCard_captured_example()
    {
        _link.ReplyRaw(Hex.Parse("E1 03 3B 03 08 00 30"));

        int? address = _client.FindCard(3, 0x000005);

        Assert.Equal("CC E1 03 F5 00 04 08 00 00 05", Hex.Format(_link.Written.Single()));
        Assert.Equal(0x080030, address);
    }

    [Theory]
    [InlineData("08 00 00", 0x080000)]
    [InlineData("08 21 18", 0x082118)]
    [InlineData("09 1A 00", 0x091A00)]
    public void FindCard_valid_address(string data, int expected)
    {
        _link.ReplyData(Hex.Parse(data));

        Assert.Equal(expected, _client.FindCard(1, 0xF21080));
    }

    [Theory]
    [InlineData("FF FF FF")]
    [InlineData("08 00 01")] // not a record start
    [InlineData("07 FF E8")] // before the table
    [InlineData("09 1A 18")] // after the table
    public void FindCard_invalid_address_is_not_found(string data)
    {
        _link.ReplyData(Hex.Parse(data));

        Assert.Null(_client.FindCard(1, 0xF21080));
    }

    [Fact]
    public void FindCard_reply_of_wrong_length_is_a_protocol_error()
    {
        _link.ReplyData(0x08, 0x00);

        Assert.Throws<JantarProtocolException>(() => _client.FindCard(1, 5));
    }

    [Theory]
    [InlineData(0xEA, 1, 1, DoorFunction.Pulse, "CC EA 01 BE 00 08 05 02 80 40 00 02 01 01")]
    [InlineData(0xEB, 1, 2, DoorFunction.Pulse, "CC EB 01 C0 00 08 05 02 80 40 00 02 02 01")]
    [InlineData(0xED, 1, 1, DoorFunction.HoldOpen, "CC ED 01 C2 00 08 05 02 80 40 00 02 01 02")]
    [InlineData(0xEE, 1, 2, DoorFunction.HoldOpen, "CC EE 01 C4 00 08 05 02 80 40 00 02 02 02")]
    [InlineData(0xE0, 1, 1, DoorFunction.Normal, "CC E0 01 B6 00 08 05 02 80 40 00 02 01 03")]
    [InlineData(0xE1, 1, 2, DoorFunction.Normal, "CC E1 01 B8 00 08 05 02 80 40 00 02 02 03")]
    [InlineData(0xE1, 1, 1, DoorFunction.DisableReader, "CC E1 01 BC 00 08 05 02 80 40 00 02 01 08")]
    [InlineData(0xE2, 1, 2, DoorFunction.DisableReader, "CC E2 01 BE 00 08 05 02 80 40 00 02 02 08")]
    [InlineData(0xE7, 1, 1, DoorFunction.EnableReader, "CC E7 01 C1 00 08 05 02 80 40 00 02 01 07")]
    [InlineData(0xE8, 1, 2, DoorFunction.EnableReader, "CC E8 01 C3 00 08 05 02 80 40 00 02 02 07")]
    [InlineData(0xEE, 2, 4, DoorFunction.EnableReader, "CC EE 02 CC CC 00 08 05 02 80 40 00 02 04 07")]
    [InlineData(0xEA, 1, 1, DoorFunction.Activate, "CC EA 01 CC CC 00 08 05 02 80 40 00 02 01 0F")]
    public void ExecuteFunction_encodes_the_captured_frame(int hdr, int controller, int door, DoorFunction f, string wire)
    {
        AdvanceTo((byte)hdr);
        _link.ReplyAck();

        _client.ExecuteFunction((byte)controller, (byte)door, f);

        Assert.Equal(wire, Hex.Format(_link.Written.Single()));
    }

    [Fact]
    public void ClearLastCard_payload()
    {
        _link.ReplyAck();

        _client.ClearLastCard(3);

        Assert.Equal("05 02 80 26 00 05 00 00 00 00 00", Hex.Format(_link.Payloads.Single()));
    }

    [Theory]
    [InlineData("E8 01 3A 20 FC 00 00 00 00 00 00 07 00 00 63 A5 79 E0 07 02 50 4F 50 37 06 0C 00 0A D3 DC 01 07 B5 FF 00 00",
        "POP7", 15, 0x0AD3DC)]
    [InlineData("E6 02 15 20 FC 00 00 00 00 00 00 07 05 06 63 A5 7C 60 07 02 50 4F 50 37 06 0C 00 F2 E1 2B 01 0D B7 FF 00 00",
        "POP7", 35, 0xF2E12B)]
    [InlineData("E4 03 6A 20 FC 00 00 00 00 00 00 01 32 9C 63 A5 7E E0 01 02 52 45 47 37 06 0C 00 4A 00 B0 01 00 BC 38 00 00",
        "REG7", 55, 0x4A00B0)]
    public void ReadStatus_parses_the_captured_status_block(string wire, string model, int second, int rfid)
    {
        byte[] w = Hex.Parse(wire);
        _link.Reply(f =>
        {
            w[0] = Frames.Hdr(f);
            return w;
        });

        var status = _client.ReadStatus(w[1]);

        Assert.Equal("06 02 80 10 00 20", Hex.Format(_link.Payloads.Single()));
        Assert.Equal(w[4..], status.Raw);
        Assert.Equal(0, status.RelayMask);
        Assert.Equal(0, status.DisabledMask);
        Assert.Equal(0, status.HeldOpenMask);
        Assert.Equal(new DateTime(2026, 12, 14, 18, 47, second), status.ControllerClock);
        Assert.Equal(model, status.Model);
        Assert.Equal(rfid, status.LastCardRfid);
        Assert.Equal(1, status.LastCardReader);
    }

    [Fact]
    public void ReadStatus_with_door_bits()
    {
        byte[] data = new byte[32];
        data[2] = 0x03;
        data[3] = 0x01;
        data[5] = 0x02;
        Hex.Parse("63 A5 79 E0").CopyTo(data, 10);
        Hex.Parse("52 45 47 37").CopyTo(data, 16);
        _link.ReplyData(data);

        var status = _client.ReadStatus(3);

        Assert.Equal((0x03, 0x01, 0x02), (status.RelayMask, status.DisabledMask, status.HeldOpenMask));
        Assert.Equal(0, status.LastCardRfid);
        Assert.Equal(0, status.LastCardReader);
    }

    // ----- event polling -----

    [Fact]
    public void GetEvents_header_only_gives_no_events_and_the_door_state()
    {
        _link.ReplyData(Hex.Parse("FC 00 01 00 00 01 00"));

        var batch = _client.GetEvents(1);

        Assert.Empty(batch.Events);
        Assert.Equal(new DoorState(0x01, 0x00, 0x01), batch.State);
    }

    [Fact]
    public void GetEvents_ACK_gives_no_events_and_no_state()
    {
        _link.ReplyAck();

        var batch = _client.GetEvents(1);

        Assert.Empty(batch.Events);
        Assert.Null(batch.State);
    }

    [Fact]
    public void GetEvents_decodes_the_event_records()
    {
        _link.ReplyData(EventData("64 A0 FA 62 02 F2 70 1F", "64 A1 20 41 0D F2 10 80", "64 A1 4A A1 01 8A DB F9"));

        var batch = _client.GetEvents(1);

        Assert.Equal("07 60", Hex.Format(_link.Payloads.Single()));
        Assert.Equal(
        [
            new EventRecord(new DateTime(2026, 12, 18, 16, 31, 19), 2, 2, 15888415),
            new EventRecord(new DateTime(2026, 12, 18, 16, 36, 2), 1, 13, 15863936),
            new EventRecord(new DateTime(2026, 12, 18, 16, 41, 21), 1, 1, 9100281),
        ], batch.Events);
        Assert.Equal(new DoorState(0, 0, 0), batch.State);
    }

    [Fact]
    public void Event_flags_follow_the_captured_sequence_60_50_40_60()
    {
        _link.ReplyData(EventData("64 A0 FA 62 02 F2 70 1F"));
        Assert.Single(_client.GetEvents(1).Events);
        _client.ConfirmEvents(1);

        _link.ReplyData(EventData("64 A0 FB 02 02 F2 D2 8B", "64 A1 0A C1 01 F2 22 CB"));
        Assert.Equal(2, _client.GetEvents(1).Events.Count);
        _client.ConfirmEvents(1);

        _link.ReplyAck();
        Assert.Empty(_client.GetEvents(1).Events);

        _link.ReplyAck();
        _client.GetEvents(1);

        Assert.Equal(["07 60", "07 50", "07 40", "07 60"], _link.Payloads.Select(Hex.Format));
    }

    [Fact]
    public void Unconfirmed_events_keep_the_flags()
    {
        _link.ReplyData(EventData("64 A0 FA 62 02 F2 70 1F"));
        _client.GetEvents(1);
        _link.ReplyData(EventData("64 A0 FA 62 02 F2 70 1F"));
        _client.GetEvents(1);

        Assert.Equal(["07 60", "07 60"], _link.Payloads.Select(Hex.Format));
    }

    [Fact]
    public void Header_only_reply_resets_the_flags()
    {
        _link.ReplyData(EventData("64 A0 FA 62 02 F2 70 1F"));
        _client.GetEvents(1);
        _client.ConfirmEvents(1);
        _link.ReplyData(NoEventsHeader);
        _client.GetEvents(1);
        _link.ReplyAck();
        _client.GetEvents(1);

        Assert.Equal(["07 60", "07 50", "07 60"], _link.Payloads.Select(Hex.Format));
    }

    [Fact]
    public void Flags_are_kept_per_controller()
    {
        _link.ReplyData(EventData("64 A0 FA 62 02 F2 70 1F"));
        _client.GetEvents(1);
        _client.ConfirmEvents(1);
        _link.ReplyAck().ReplyAck();
        _client.GetEvents(2);
        _client.GetEvents(1);

        Assert.Equal(["07 60", "07 60", "07 50"], _link.Payloads.Select(Hex.Format));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(7 + 8 * 9)]
    public void Event_reply_that_is_not_7_plus_8n_bytes_is_a_protocol_error(int length)
    {
        byte[] data = new byte[length];
        for (int i = 7; i + 8 <= length; i += 8)
            Hex.Parse("64 A0 FA 62 02 F2 70 1F").CopyTo(data, i);
        _link.ReplyData(data);

        Assert.Throws<JantarProtocolException>(() => _client.GetEvents(1));
    }
}
