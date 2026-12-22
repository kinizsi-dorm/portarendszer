namespace GateEmulator;

/// <summary>Anti-passback state in bits 1-0 of the flags byte.</summary>
public enum Side { None = 0, Inside = 1, Outside = 2 }

/// <summary>One 24-byte card record as the controller stores it.</summary>
public sealed record StoredCard(int Rfid, byte Group, bool ExpiryCheck, DateOnly? Expiry, Side Side)
{
    /// <summary>The server writes this date when a visit has no validity end.</summary>
    private static readonly DateOnly NoEnd = new(2099, 12, 30);

    public bool Allowed => Group == 1;

    /// <summary>The card works until the end of the stored date. An impossible date counts as expired.</summary>
    public bool IsExpired(DateTime now) => ExpiryCheck && (Expiry is not { } e || e < DateOnly.FromDateTime(now));

    public string Describe(DateTime now)
    {
        var text = "allowed";
        if (!Allowed) text = "no access";
        else if (IsExpired(now)) text = $"expired {Expiry:yyyy-MM-dd}";
        else if (ExpiryCheck) text = Expiry == NoEnd ? "allowed, no end date" : $"until {Expiry:yyyy-MM-dd}";
        return Side == Side.None ? text : $"{text}, {Side.ToString().ToLowerInvariant()}";
    }

    public static StoredCard Decode(ReadOnlySpan<byte> r)
    {
        int date = (r[7] << 8) | r[8];
        int year = 2000 + (date >> 9), month = (date >> 5) & 15, day = date & 31;
        DateOnly? expiry = month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;
        return new StoredCard((r[0] << 16) | (r[1] << 8) | r[2], r[3], (r[4] & 0x80) != 0, expiry, (Side)(r[4] & 3));
    }
}

/// <summary>The card table of one controller: 3008 records of 24 bytes from address 080000.</summary>
public sealed class CardTable
{
    public const int Address = 0x080000;
    public const int RecordSize = 24;
    private const int MaxCards = 3008;

    private readonly byte[] _data = new byte[MaxCards * RecordSize];

    public static bool Contains(int address) => address >= Address && address < Address + MaxCards * RecordSize;

    public byte this[int address]
    {
        get => _data[address - Address];
        set => _data[address - Address] = value;
    }

    public void Clear() => Array.Clear(_data);

    /// <summary>Address of the card's record, or null when the card is not in the table.</summary>
    public int? Find(int rfid)
    {
        for (int i = 0; i < _data.Length; i += RecordSize)
        {
            int n = RfidAt(i);
            if (n == 0) return null;
            if (n == rfid) return Address + i;
        }
        return null;
    }

    public StoredCard? Get(int rfid) => Find(rfid) is { } a ? At(a) : null;

    /// <summary>The record that holds the given address.</summary>
    public StoredCard At(int address)
    {
        int i = (address - Address) / RecordSize * RecordSize;
        return StoredCard.Decode(_data.AsSpan(i, RecordSize));
    }

    /// <summary>All cards up to the first empty record.</summary>
    public List<StoredCard> All()
    {
        var list = new List<StoredCard>();
        for (int i = 0; i < _data.Length && RfidAt(i) != 0; i += RecordSize)
            list.Add(StoredCard.Decode(_data.AsSpan(i, RecordSize)));
        return list;
    }

    private int RfidAt(int i) => (_data[i] << 16) | (_data[i + 1] << 8) | _data[i + 2];
}
