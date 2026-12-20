using System.Text;

namespace Jantar.Driver;

/// <summary>Byte rules of request and reply frames (spec section 4).</summary>
internal static class FrameCodec
{
    public const byte Start = 0xCC;
    public const byte Ack = 0xFC;

    /// <summary>A reply <c>len</c> of this value or more is a protocol error.</summary>
    public const int MaxReplyLength = 0xC0;

    /// <summary>
    /// Builds <c>CC hdr addr chk Lhi Llo payload</c>; every byte after the start byte that equals CC is sent twice.
    /// </summary>
    public static byte[] EncodeRequest(byte hdr, byte addr, ReadOnlySpan<byte> payload, byte cryptByte)
    {
        if (payload.Length > 0xFFFF)
            throw new ArgumentException("Payload longer than 65535 bytes.", nameof(payload));

        byte lhi = (byte)(payload.Length >> 8);
        byte llo = (byte)payload.Length;
        int sum = hdr + addr + lhi + llo;
        foreach (byte b in payload)
            sum += b;
        byte chk = (byte)((sum & 0xFF) ^ cryptByte);

        var frame = new List<byte>(payload.Length + 8) { Start };
        Put(hdr);
        Put(addr);
        Put(chk);
        Put(lhi);
        Put(llo);
        foreach (byte b in payload)
            Put(b);
        return frame.ToArray();

        void Put(byte b)
        {
            frame.Add(b);
            if (b == Start)
                frame.Add(Start);
        }
    }

    /// <summary>Validates a complete reply (<c>hdr addr FC</c> or <c>hdr addr chk len data</c>) and returns its data, empty for ACK.</summary>
    public static byte[] ParseReply(ReadOnlySpan<byte> wire, byte hdr, byte addr, byte cryptByte)
    {
        if (wire.Length < 3)
            throw new JantarProtocolException($"Reply of {wire.Length} bytes is too short.");
        CheckEcho(wire[0], wire[1], hdr, addr);
        if (wire[2] == Ack)
        {
            if (wire.Length != 3)
                throw new JantarProtocolException($"ACK reply has {wire.Length} bytes instead of 3.");
            return [];
        }
        if (wire.Length < 4)
            throw new JantarProtocolException("Data reply without len byte.");
        CheckLength(wire[3]);
        if (wire.Length != 4 + wire[3])
            throw new JantarProtocolException($"Data reply has {wire.Length - 4} data bytes, len says {wire[3]}.");
        var data = wire[4..];
        CheckChecksum(wire[2], data, cryptByte);
        return data.ToArray();
    }

    public static void CheckEcho(byte gotHdr, byte gotAddr, byte hdr, byte addr)
    {
        if (gotHdr != hdr)
            throw new JantarProtocolException($"Reply hdr {gotHdr:X2}, expected {hdr:X2}.");
        if (gotAddr != addr)
            throw new JantarProtocolException($"Reply addr {gotAddr:X2}, expected {addr:X2}.");
    }

    public static void CheckLength(byte len)
    {
        if (len >= MaxReplyLength)
            throw new JantarProtocolException($"Reply len {len:X2} is not below C0.");
    }

    /// <summary><c>chk = (len + sum(data)) AND 0xFF XOR crypt</c>; FD is accepted when the computed value is FC.</summary>
    public static void CheckChecksum(byte chk, ReadOnlySpan<byte> data, byte cryptByte)
    {
        int sum = data.Length;
        foreach (byte b in data)
            sum += b;
        byte expected = (byte)((sum & 0xFF) ^ cryptByte);
        if (chk != expected && !(expected == Ack && chk == 0xFD))
            throw new JantarProtocolException($"Reply chk {chk:X2}, expected {expected:X2}.");
    }

    /// <summary>Bytes as upper-case hex separated by spaces, for example <c>CC E1 01</c>.</summary>
    public static string Hex(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (byte b in bytes)
        {
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(b.ToString("X2"));
        }
        return sb.ToString();
    }
}
