using System.Text;

namespace GateEmulator;

/// <summary>Event codes as the server shows them.</summary>
public static class EventCode
{
    public const int Entry = 1, Exit = 2, Pass = 3, Denied = 13, PathError = 14, CardX = 16, Reset = 20,
        PowerOn = 22, PowerOff = 23, BatteryOff = 24, ReaderDisabled = 37, Expired = 41;

    public static string Name(int code) => code switch
    {
        Entry => "Entry",
        Exit => "Exit",
        Pass => "Pass",
        Denied => "Denied",
        PathError => "Path error",
        CardX => "CardX",
        Reset => "Reset",
        PowerOn => "DC on",
        PowerOff => "DC off",
        BatteryOff => "Battery off",
        ReaderDisabled => "Reader disabled",
        Expired => "Expired",
        _ => "Event",
    };

    /// <summary>Let in or out.</summary>
    public static bool IsPass(int code) => code is Entry or Exit or Pass;
}

/// <summary>A reader in use; door number = reader number.</summary>
public sealed record Reader(int Controller, int Number, string Name, int PassCode)
{
    public static readonly Reader[] All =
    [
        new(1, 1, "F IN", EventCode.Entry),
        new(1, 2, "F OUT", EventCode.Exit),
        new(2, 2, "L IN", EventCode.Entry),
        new(2, 1, "L OUT", EventCode.Exit),
        new(3, 1, "Key pickup", EventCode.Pass),
    ];
}

/// <summary>What the window shows of one controller.</summary>
public sealed record ControllerView(
    bool Online, DateTime? LastRequest, DateTime Clock, byte Relay, byte Disabled, byte Held, int Cards, int WaitingEvents);

/// <summary>
/// One emulated controller: memory, card table, door and reader state, clock and event queue. It answers the
/// server's requests and decides about a card from its own card table only. Safe to use from two threads.
/// </summary>
public sealed class Controller(int address, string name, Action<string> log, Func<DateTime>? pcTime = null)
{
    private const int StatusAddress = 0x028010;
    private const int StatusSize = 32;
    private const int LastCardOffset = 22;
    private const int FunctionRegister = 0x028040;
    private const int MaxEventsPerReply = 8;
    private const int MaxReadLength = 0xBF;

    private readonly Lock _lock = new();
    private readonly Func<DateTime> _pcTime = pcTime ?? (() => DateTime.Now);
    private readonly CardTable _cards = new();
    private readonly Dictionary<int, byte> _memory = [];
    private readonly byte[] _lastCard = new byte[5]; // 00, RFID (3 bytes), reader
    private readonly DateTime[] _pulseEnd = new DateTime[8];
    private readonly Queue<byte[]> _events = new();
    private readonly List<byte[]> _sent = []; // sent, not yet confirmed by the server
    private readonly Dictionary<int, DateTime> _changed = [];
    private int _lastToggle;
    private byte _disabled, _held;
    private TimeSpan _clockOffset;
    private bool _online = true;
    private DateTime? _lastRequest;
    private int _tableVersion;

    public int Address { get; } = address;
    public string Name { get; } = name;

    /// <summary>Global anti-passback: only on the two gates.</summary>
    private bool Apb => Address != 3;

    /// <summary>Off: no request is answered. Events still queue.</summary>
    public bool Online
    {
        get { lock (_lock) return _online; }
        set { lock (_lock) _online = value; }
    }

    /// <summary>Grows with every change of the card table.</summary>
    public int TableVersion { get { lock (_lock) return _tableVersion; } }

    public ControllerView View()
    {
        lock (_lock)
            return new ControllerView(_online, _lastRequest, Clock, Relay, _disabled, _held, _cards.All().Count,
                _events.Count + _sent.Count);
    }

    public List<StoredCard> Cards() { lock (_lock) return _cards.All(); }

    /// <summary>Cards whose record the server or a passage changed after the given PC time (not full downloads).</summary>
    public HashSet<int> ChangedSince(DateTime time)
    {
        lock (_lock) return _changed.Where(c => c.Value >= time).Select(c => c.Key).ToHashSet();
    }

    private DateTime Clock => _pcTime() + _clockOffset;

    private byte Relay
    {
        get
        {
            byte mask = _held;
            for (int i = 0; i < 8; i++)
                if (_pcTime() < _pulseEnd[i]) mask |= (byte)(1 << i);
            return mask;
        }
    }

    // ---- at the readers ----

    /// <summary>
    /// A card is touched to a reader. Returns the event code. <paramref name="forcedDenial"/> replaces the decision.
    /// </summary>
    public int Touch(Reader reader, int rfid, int? forcedDenial = null)
    {
        if (forcedDenial is { } f && EventCode.IsPass(f)) throw new ArgumentException("A pass cannot be forced.", nameof(forcedDenial));
        lock (_lock)
        {
            _lastCard[0] = 0;
            PutRfid(_lastCard.AsSpan(1), rfid);
            _lastCard[4] = (byte)reader.Number;

            int code = forcedDenial ?? Decide(reader, rfid);
            if (Apb && EventCode.IsPass(code) && _cards.Find(rfid) is { } a)
            {
                _cards[a + 4] = (byte)((_cards[a + 4] & 0xFC) | (int)(code == EventCode.Entry ? Side.Inside : Side.Outside));
                TableChanged(rfid);
            }
            Queue(PackTime(Clock, reader.Number), code, rfid);
            log($"{reader.Name}: card {rfid} -> {code} {EventCode.Name(code)}");
            return code;
        }
    }

    private int Decide(Reader reader, int rfid)
    {
        if ((_disabled & (1 << (reader.Number - 1))) != 0) return EventCode.ReaderDisabled;
        if (_cards.Get(rfid) is not { } card) return EventCode.CardX;
        if (card.IsExpired(Clock)) return EventCode.Expired;
        if (!card.Allowed) return EventCode.Denied;
        if (Apb && reader.PassCode == EventCode.Entry && card.Side == Side.Inside) return EventCode.PathError;
        if (Apb && reader.PassCode == EventCode.Exit && card.Side == Side.Outside) return EventCode.PathError;
        return reader.PassCode;
    }

    /// <summary>Power, battery and reset events: no reader, no card.</summary>
    public void SystemEvent(int code)
    {
        lock (_lock) Queue(PackTime(Clock, 0), code, 0);
        log($"{Name}: {code} {EventCode.Name(code)}");
    }

    /// <summary>A passage at reader 1 whose time bytes are not a valid date.</summary>
    public void BadTimeEvent(int rfid)
    {
        var reader = Reader.All.First(r => r.Controller == Address && r.Number == 1);
        lock (_lock) Queue([0, 0, 0, 1], reader.PassCode, rfid);
        log($"{reader.Name}: card {rfid} -> event with bad time");
    }

    private void Queue(byte[] time, int code, int rfid)
    {
        var record = new byte[8];
        time.CopyTo(record, 0);
        record[4] = code == EventCode.CardX ? (byte)0x88 : (byte)code; // CardX is sent as "button 1, code 0"
        PutRfid(record.AsSpan(5), rfid);
        _events.Enqueue(record);
    }

    // ---- requests of the server ----

    /// <summary>Returns the reply bytes, or null when the controller does not answer.</summary>
    public byte[]? Handle(Request request)
    {
        lock (_lock)
        {
            if (!_online) return null;
            _lastRequest = _pcTime();
            var data = Execute(request.Payload);
            if (data == null) return [request.Hdr, request.Address, 0xFC]; // ACK
            byte chk = (byte)(data.Length + data.Sum(b => b));
            if (chk == 0xFC) chk = 0xFD; // FC would mean ACK
            return [request.Hdr, request.Address, chk, (byte)data.Length, .. data];
        }
    }

    /// <summary>Returns the reply data, or null for ACK.</summary>
    private byte[]? Execute(byte[] p)
    {
        int Address3() => (p[1] << 16) | (p[2] << 8) | p[3];
        int Length2() => (p[4] << 8) | p[5];
        switch (p[0])
        {
            case 0x03 when p.Length == 2:
                if (p[1] == 0x01)
                {
                    _cards.Clear();
                    _changed.Clear();
                    _tableVersion++;
                    log($"{Name}: full download started, card table cleared");
                }
                return null;
            case 0x04 when p.Length == 9:
                SetClock(p);
                return null;
            case 0x05 when p.Length > 6 && p.Length == 6 + Length2():
                Write(Address3(), p.AsSpan(6));
                return null;
            case 0x06 when p.Length == 6 && Length2() <= MaxReadLength:
                return Read(Address3(), Length2());
            case 0x07 when p.Length == 2:
                return Poll(p[1]);
            case 0x08 when p.Length == 4:
                int a = _cards.Find(Address3()) ?? 0xFFFFFF;
                return [(byte)(a >> 16), (byte)(a >> 8), (byte)a];
            default:
                log($"{Name}: unknown request {Convert.ToHexString(p)}");
                return null;
        }
    }

    private void SetClock(byte[] p)
    {
        try
        {
            var time = new DateTime(2000 + p[2], p[3], p[4], p[5], p[6], p[7]);
            _clockOffset = time - _pcTime();
            log($"{Name}: clock set to {time:yyyy-MM-dd HH:mm:ss}");
        }
        catch (ArgumentOutOfRangeException)
        {
            log($"{Name}: invalid clock {Convert.ToHexString(p)}");
        }
    }

    /// <summary>
    /// Event poll. Bit 5 set: a new series starts. Otherwise a changed bit 4 confirms the events sent last;
    /// until then the same events are sent again.
    /// </summary>
    private byte[] Poll(byte flags)
    {
        int toggle = flags & 0x10;
        if ((flags & 0x20) == 0 && toggle != _lastToggle) _sent.Clear();
        _lastToggle = toggle;
        if (_sent.Count == 0)
            while (_sent.Count < MaxEventsPerReply && _events.TryDequeue(out var e)) _sent.Add(e);
        return [.. Status().AsSpan(0, 7), .. _sent.SelectMany(e => e)];
    }

    private void Write(int address, ReadOnlySpan<byte> data)
    {
        if (address == FunctionRegister && data.Length == 2)
        {
            Function(data[0], data[1]);
            return;
        }

        // Shorter than a record: one card is changed (check-in, check-out, anti-passback). Otherwise a full download.
        bool oneCard = CardTable.Contains(address) && data.Length < CardTable.RecordSize;
        var before = oneCard ? _cards.At(address) : null;

        for (int i = 0; i < data.Length; i++)
        {
            int a = address + i;
            int status = a - StatusAddress;
            if (CardTable.Contains(a)) _cards[a] = data[i];
            else if (status is >= LastCardOffset and < LastCardOffset + 5) _lastCard[status - LastCardOffset] = data[i];
            else _memory[a] = data[i];
        }

        if (CardTable.Contains(address)) _tableVersion++;
        if (before != null)
        {
            var after = _cards.At(address);
            TableChanged(after.Rfid);
            log($"{Name}: card {after.Rfid} changed by the server: {before.Describe(Clock)} -> {after.Describe(Clock)}");
        }
        else if (address == StatusAddress + LastCardOffset) log($"{Name}: last card read cleared");
    }

    private void TableChanged(int rfid)
    {
        _tableVersion++;
        _changed[rfid] = _pcTime();
    }

    private byte[] Read(int address, int length)
    {
        var status = Status();
        var data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            int a = address + i;
            if (CardTable.Contains(a)) data[i] = _cards[a];
            else if (a is >= StatusAddress and < StatusAddress + StatusSize) data[i] = status[a - StatusAddress];
            else data[i] = _memory.GetValueOrDefault(a);
        }
        return data;
    }

    private byte[] Status()
    {
        var s = new byte[StatusSize];
        s[0] = 0xFC;
        s[2] = Relay;
        s[3] = _disabled;
        s[5] = _held;
        PackTime(Clock, 0).CopyTo(s, 10);
        Encoding.ASCII.GetBytes(Address == 3 ? "REG7" : "POP7").CopyTo(s, 16);
        _lastCard.CopyTo(s, LastCardOffset);
        return s;
    }

    private void Function(byte door, byte function)
    {
        if (door is < 1 or > 8)
        {
            log($"{Name}: function {function:X2} for unknown door {door}");
            return;
        }
        byte bit = (byte)(1 << (door - 1));
        string text;
        switch (function)
        {
            case 0x01:
                _pulseEnd[door - 1] = _pcTime().AddSeconds(Address == 3 ? 3 : 1);
                text = "one-time open";
                break;
            case 0x02:
                _held |= bit;
                text = "permanent open ON";
                break;
            case 0x03:
                _held &= (byte)~bit;
                _pulseEnd[door - 1] = default;
                text = "permanent open OFF";
                break;
            case 0x07:
                _disabled &= (byte)~bit;
                text = "reader enabled";
                break;
            case 0x08:
                _disabled |= bit;
                text = "reader DISABLED";
                break;
            case 0x0F:
                log($"{Name}: full download finished, {_cards.All().Count} cards");
                return;
            default:
                text = $"unknown function {function:X2}";
                break;
        }
        var reader = Reader.All.FirstOrDefault(r => r.Controller == Address && r.Number == door);
        log($"{Name}: door {door} ({reader?.Name ?? "not used"}) {text}");
    }

    private static void PutRfid(Span<byte> target, int rfid)
    {
        target[0] = (byte)(rfid >> 16);
        target[1] = (byte)(rfid >> 8);
        target[2] = (byte)rfid;
    }

    /// <summary>The 4-byte packed time with the reader number in the last 4 bits.</summary>
    internal static byte[] PackTime(DateTime t, int reader) =>
    [
        (byte)(((t.Year & 1) << 7) | (t.Month << 3) | (t.Day >> 2)),
        (byte)(((t.Day & 3) << 6) | (t.Hour << 1) | (t.Minute >> 5)),
        (byte)(((t.Minute & 31) << 3) | (t.Second >> 3)),
        (byte)(((t.Second & 7) << 5) | reader),
    ];
}
