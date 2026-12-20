namespace Jantar.Driver.Tests;

public class FrameCodecTests
{
    [Theory]
    [MemberData(nameof(Vectors.RequestData), MemberType = typeof(Vectors))]
    public void Request_vector_encodes_to_its_wire_bytes(string hdr, int addr, string payload, string wire)
    {
        byte[] frame = FrameCodec.EncodeRequest(Convert.ToByte(hdr, 16), (byte)addr, Hex.Parse(payload), 0);

        Assert.Equal(wire, Hex.Format(frame));
    }

    [Fact]
    public void Seven_request_vectors_need_CC_stuffing_and_encode_exactly()
    {
        var stuffed = Vectors.Requests
            .Where(r => Hex.Parse(r.GetProperty("wire").GetString()!).Skip(1).Contains((byte)0xCC))
            .ToList();

        Assert.Equal(7, stuffed.Count);
        foreach (var r in stuffed)
        {
            byte[] frame = FrameCodec.EncodeRequest(Convert.ToByte(r.GetProperty("hdr").GetString(), 16),
                (byte)r.GetProperty("addr").GetInt32(), Hex.Parse(r.GetProperty("payload").GetString()!), 0);
            Assert.Equal(r.GetProperty("wire").GetString(), Hex.Format(frame));
        }
    }

    [Fact]
    public void Status_read_example_of_the_spec()
    {
        byte[] frame = FrameCodec.EncodeRequest(0xE1, 1, Hex.Parse("06 02 80 10 00 20"), 0);

        Assert.Equal("CC E1 01 A0 00 06 06 02 80 10 00 20", Hex.Format(frame));
    }

    [Fact]
    public void Crypt_byte_is_xored_into_the_request_checksum()
    {
        byte[] frame = FrameCodec.EncodeRequest(0xE1, 1, Hex.Parse("06 02 80 10 00 20"), 0x0F);

        Assert.Equal("CC E1 01 AF 00 06 06 02 80 10 00 20", Hex.Format(frame));
    }

    [Theory]
    [MemberData(nameof(Vectors.ReplyData), MemberType = typeof(Vectors))]
    public void Reply_vector_parses_to_its_data(string requestPayload, string wire, string data)
    {
        _ = requestPayload;
        byte[] w = Hex.Parse(wire);

        Assert.Equal(data, Hex.Format(FrameCodec.ParseReply(w, w[0], w[1], 0)));
    }

    [Fact]
    public void Ack_reply_parses_to_empty_data()
    {
        Assert.Empty(FrameCodec.ParseReply(Hex.Parse("E1 01 FC"), 0xE1, 1, 0));
    }

    [Fact]
    public void FD_is_accepted_when_the_computed_checksum_is_FC()
    {
        Assert.Equal("FB", Hex.Format(FrameCodec.ParseReply(Hex.Parse("E1 01 FD 01 FB"), 0xE1, 1, 0)));
    }

    [Theory]
    [InlineData("E2 03 3B 03 08 00 30")] // wrong hdr
    [InlineData("E1 02 3B 03 08 00 30")] // wrong addr
    [InlineData("E1 03 3C 03 08 00 30")] // wrong chk
    [InlineData("E1 03 3B C0 08 00 30")] // len >= C0
    [InlineData("E1 03 3B 04 08 00 30")] // len does not match
    [InlineData("E1 03 FC 00")]          // ACK with extra byte
    public void Invalid_reply_is_a_protocol_error(string wire)
    {
        Assert.Throws<JantarProtocolException>(() => FrameCodec.ParseReply(Hex.Parse(wire), 0xE1, 3, 0));
    }
}
