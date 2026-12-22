namespace Jantar.Driver;

/// <summary>
/// One 8-byte event record: packed time with reader, event code, RFID number.
/// <see cref="Time"/> is <see cref="ZeroTime"/> when the record holds an impossible date or time.
/// </summary>
public sealed record EventRecord(DateTime Time, int Reader, int Code, int Rfid)
{
    internal const int Size = 8;

    /// <summary>The legacy program's zero time, stored for an event with an impossible date or time.</summary>
    public static readonly DateTime ZeroTime = new(1899, 12, 30);

    internal static EventRecord Decode(ReadOnlySpan<byte> rec, DateTime now)
    {
        if (!PackedTime.TryDecode(rec[..4], now, out var time, out int reader))
            time = ZeroTime;
        int rfid = (rec[5] << 16) | (rec[6] << 8) | rec[7];
        return new EventRecord(time, reader, DecodeCode(rec[4], rfid), rfid);
    }

    /// <summary>
    /// Event code of byte 4, as the legacy program splits it. Bit 7 off: bits 6-0 are the code.
    /// Bit 7 on: bits 6-3 are a button number and bits 2-0 the code, where 5 means 13 (denied)
    /// and 0 with a button and a card means 16 (CardX).
    /// </summary>
    private static int DecodeCode(byte b, int rfid)
    {
        if ((b & 0x80) == 0) return b;
        int button = (b >> 3) & 0x0F;
        int code = b & 0x07;
        return code switch
        {
            5 => 13,
            0 when button != 0 && rfid != 0 => 16,
            _ => code,
        };
    }
}

/// <summary>Live door state; bit n-1 = door n.</summary>
public sealed record DoorState(byte RelayMask, byte DisabledMask, byte HeldOpenMask);

/// <summary>
/// Result of one event poll. <see cref="State"/> comes from header bytes 2, 3 and 5 of a data reply;
/// it is null when the controller answered ACK.
/// </summary>
public sealed record EventBatch(IReadOnlyList<EventRecord> Events, DoorState? State)
{
    internal const int HeaderSize = 7;
    internal const int MaxEvents = 8;

    /// <summary>Parses the reply data of a <c>07</c> poll: empty (ACK) or 7 + 8n bytes, n = 0-8.</summary>
    internal static EventBatch Parse(byte[] data, DateTime now)
    {
        if (data.Length == 0)
            return new EventBatch([], null);

        int n = (data.Length - HeaderSize) / EventRecord.Size;
        if (data.Length < HeaderSize || (data.Length - HeaderSize) % EventRecord.Size != 0 || n > MaxEvents)
            throw new JantarProtocolException($"Event reply of {data.Length} bytes is not 7 + 8n (n = 0-8).");

        var events = new EventRecord[n];
        for (int i = 0; i < n; i++)
            events[i] = EventRecord.Decode(data.AsSpan(HeaderSize + i * EventRecord.Size, EventRecord.Size), now);
        return new EventBatch(events, new DoorState(data[2], data[3], data[5]));
    }
}
