namespace Jantar.Driver.Tests;

public class CodecTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 10, 0, 0);

    [Theory]
    [MemberData(nameof(Vectors.EventData), MemberType = typeof(Vectors))]
    public void Event_vector_decodes_to_its_fields(string record, int month, int day, int hour, int minute, int second,
        int reader, int code, int card)
    {
        var e = EventRecord.Decode(Hex.Parse(record), Now);

        Assert.Equal(new DateTime(2026, month, day, hour, minute, second), e.Time);
        Assert.Equal(reader, e.Reader);
        Assert.Equal(code, e.Code);
        Assert.Equal(card, e.Rfid);
    }

    [Fact]
    public void Packed_time_decodes_time_and_reader()
    {
        var (time, reader) = PackedTime.Decode(Hex.Parse("64 A0 FA 62"), Now);

        Assert.Equal(new DateTime(2026, 12, 18, 16, 31, 19), time);
        Assert.Equal(2, reader);
    }

    [Fact]
    public void Packed_time_month_after_the_current_month_is_last_year()
    {
        var (time, _) = PackedTime.Decode(Hex.Parse("64 A0 FA 62"), new DateTime(2027, 1, 2));

        Assert.Equal(new DateTime(2026, 12, 18, 16, 31, 19), time);
    }

    [Fact]
    public void Packed_time_with_month_0_is_a_protocol_error()
    {
        Assert.Throws<JantarProtocolException>(() => PackedTime.Decode(new byte[4], Now));
    }

    [Theory]
    [InlineData("00 00 00 02")] // month 0, day 0
    [InlineData("6F C0 00 02")] // month 13, day 31
    [InlineData("17 80 00 02")] // 30 February
    [InlineData("64 B0 00 02")] // hour 24
    [InlineData("64 A1 E0 02")] // minute 60
    [InlineData("64 A0 07 82")] // second 60
    public void Event_with_an_impossible_time_gets_zero_time_and_keeps_the_other_fields(string time)
    {
        var e = EventRecord.Decode(Hex.Parse(time + " 0D F2 10 80"), Now);

        Assert.Equal(new EventRecord(new DateTime(1899, 12, 30), 2, 13, 0xF21080), e);
    }

    [Theory]
    [InlineData("01", 1)]
    [InlineData("0D", 13)]
    [InlineData("10", 16)]
    [InlineData("29", 41)]
    [InlineData("81", 1)]  // bit 7: button 0, code 1
    [InlineData("9A", 2)]  // button 3, code 2
    [InlineData("85", 13)] // code 5 means 13
    [InlineData("88", 16)] // button 1, code 0: CardX
    [InlineData("F8", 16)] // button 15, code 0: CardX
    [InlineData("80", 0)]  // no button: stays 0
    public void Event_code_byte_is_split_like_the_legacy_program(string code, int expected)
    {
        Assert.Equal(expected, EventRecord.Decode(Hex.Parse($"64 A0 FA 62 {code} F2 10 80"), Now).Code);
    }

    [Fact]
    public void Event_code_0_with_a_button_but_no_card_stays_0()
    {
        Assert.Equal(0, EventRecord.Decode(Hex.Parse("64 A0 FA 62 88 00 00 00"), Now).Code);
    }

    [Theory]
    [InlineData("35 93", 2026, 12, 19)]
    [InlineData("C7 9E", 2099, 12, 30)]
    public void Expiry_codec_round_trip(string hex, int year, int month, int day)
    {
        byte[] b = Hex.Parse(hex);
        ushort v = (ushort)((b[0] << 8) | b[1]);

        Assert.Equal(v, ExpiryCodec.Encode(new DateOnly(year, month, day)));
        Assert.Equal(new DateOnly(year, month, day), ExpiryCodec.Decode(v));
    }

    [Fact]
    public void Card_record_example_of_the_spec()
    {
        var card = new CardRecord(0xF21080, 1, true, new DateOnly(2026, 12, 19));

        Assert.Equal("F2 10 80 01 80 00 00 35 93 00 00 " + string.Join(" ", Enumerable.Repeat("00", 13)),
            Hex.Format(card.ToBytes()));
    }

    [Fact]
    public void Card_record_without_expiry_check_has_zero_date()
    {
        var bytes = new CardRecord(0x0A3EC8, 2, false, null).ToBytes();

        Assert.Equal(24, bytes.Length);
        Assert.Equal("0A 3E C8 02 00 00 00 00 00 00 00", Hex.Format(bytes.Take(11)));
        Assert.All(bytes.Skip(11), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Card_record_after_check_out()
    {
        var bytes = new CardRecord(0x8ADBF9, 2, true, new DateOnly(2099, 12, 30)).ToBytes();

        Assert.Equal("8A DB F9 02 80 00 00 C7 9E 00 00", Hex.Format(bytes.Take(11)));
    }
}
