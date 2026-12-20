namespace Jantar.Driver;

/// <summary>One 24-byte record of the card table at 080000.</summary>
public sealed record CardRecord(int Rfid, byte Group, bool ExpiryCheck, DateOnly? Expiry)
{
    public const int Size = 24;

    /// <summary>
    /// RFID (3 bytes, big-endian), group, flags (80 when ExpiryCheck, else 00), 00 00,
    /// expiry (00 00 when the check is off or there is no date), 00 00, 13 zero bytes (name field).
    /// </summary>
    public byte[] ToBytes()
    {
        if (Rfid < 0 || Rfid > 0xFFFFFF)
            throw new ArgumentOutOfRangeException(nameof(Rfid), Rfid, "RFID number must fit in 3 bytes.");

        var b = new byte[Size];
        b[0] = (byte)(Rfid >> 16);
        b[1] = (byte)(Rfid >> 8);
        b[2] = (byte)Rfid;
        b[3] = Group;
        b[4] = ExpiryCheck ? (byte)0x80 : (byte)0x00;
        if (ExpiryCheck && Expiry is { } expiry)
        {
            ushort v = ExpiryCodec.Encode(expiry);
            b[7] = (byte)(v >> 8);
            b[8] = (byte)v;
        }
        return b;
    }
}
