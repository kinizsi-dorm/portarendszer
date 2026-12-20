namespace Jantar.Driver;

/// <summary>One 8-byte event record: packed time with reader, event code, RFID number.</summary>
public sealed record EventRecord(DateTime Time, int Reader, int Code, int Rfid)
{
    internal const int Size = 8;

    internal static EventRecord Decode(ReadOnlySpan<byte> rec, DateTime now)
    {
        var (time, reader) = PackedTime.Decode(rec[..4], now);
        return new EventRecord(time, reader, rec[4], (rec[5] << 16) | (rec[6] << 8) | rec[7]);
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
