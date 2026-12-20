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
