using System.Text;
using Jantar.Driver;

namespace JantarAC.Service.Tests.Hardware;

/// <summary>One request seen on the bus: controller address, request payload (un-stuffed) and the wire bytes.</summary>
public sealed record Frame(byte Address, byte[] Payload, byte[] Wire)
{
    public string Hex => Fake.Hex(Payload);
    public byte Command => Payload[0];
    public override string ToString() => $"ctrl {Address}: {Hex}";
}

public static class Fake
{
    public static string Hex(ReadOnlySpan<byte> b)
    {
        var sb = new StringBuilder();
        foreach (var x in b)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(x.ToString("X2"));
        }
        return sb.ToString();
    }

    public static byte[] Bytes(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToArray();

    /// <summary>Packed time (spec section 4) with the reader number in b3 bits 3-0.</summary>
    public static byte[] PackTime(DateTime t, int reader) =>
    [
        (byte)((t.Month << 3) | (t.Day >> 2)),
        (byte)(((t.Day & 3) << 6) | (t.Hour << 1) | (t.Minute >> 5)),
        (byte)(((t.Minute & 31) << 3) | (t.Second >> 3)),
        (byte)(((t.Second & 7) << 5) | (reader & 0x0F)),
    ];
}

/// <summary>
/// In-memory RS-485 bus with up to three Jantar controllers. Decodes every request frame (start byte,
/// un-stuffing, checksum), records it per controller and answers like the real controllers.
/// </summary>
public sealed class FakeBus : ISerialLink
{
    private readonly Lock _lock = new();
    private readonly Queue<byte> _input = new();
    private readonly List<Frame> _all = [];

    public FakeBus()
    {
        for (byte a = 1; a <= 3; a++) Controllers[a] = new FakeController(a);
        Controllers[1].Model = "POP7";
        Controllers[2].Model = "POP7";
        Controllers[3].Model = "REG7";
    }

    public Dictionary<byte, FakeController> Controllers { get; } = [];
    public FakeController this[int address] => Controllers[(byte)address];

    /// <summary>COM1 gone: Open and Write throw <see cref="JantarPortException"/>.</summary>
    public volatile bool Broken;

    public int OpenCount { get; private set; }
    public bool IsOpen { get; private set; }

    /// <summary>Every request in order, all controllers.</summary>
    public List<Frame> Frames { get { lock (_lock) return [.. _all]; } }

    public void ClearFrames()
    {
        lock (_lock)
        {
            _all.Clear();
            foreach (var c in Controllers.Values) c.ClearFrames();
        }
    }

    public void Open()
    {
        if (Broken) throw new JantarPortException("fake COM1 cannot be opened");
        IsOpen = true;
        OpenCount++;
    }

    public void Close() => IsOpen = false;
    public void Dispose() => Close();

    public void DiscardInput()
    {
        if (Broken || !IsOpen) throw new JantarPortException("fake COM1 lost");
        lock (_lock) _input.Clear();
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (Broken || !IsOpen) throw new JantarPortException("fake COM1 lost");
        var wire = data.ToArray();
        lock (_lock)
        {
            var (hdr, addr, payload) = Decode(wire);
            var frame = new Frame(addr, payload, wire);
            _all.Add(frame);
            if (!Controllers.TryGetValue(addr, out var ctrl)) return; // nobody answers
            var reply = ctrl.Handle(hdr, frame);
            if (reply != null)
                foreach (var b in reply) _input.Enqueue(b);
        }
    }

    public int ReadByte(TimeSpan timeout)
    {
        if (Broken) throw new JantarPortException("fake COM1 lost");
        lock (_lock) return _input.Count > 0 ? _input.Dequeue() : -1;
    }

    /// <summary>Checks start byte, stuffing, length and checksum of a request; returns hdr, addr and payload.</summary>
    public static (byte Hdr, byte Addr, byte[] Payload) Decode(byte[] wire)
    {
        if (wire.Length < 6 || wire[0] != 0xCC) throw new InvalidOperationException("bad start byte: " + Fake.Hex(wire));
        var body = new List<byte>();
        for (int i = 1; i < wire.Length; i++)
        {
            body.Add(wire[i]);
            if (wire[i] == 0xCC)
            {
                if (i + 1 >= wire.Length || wire[i + 1] != 0xCC) throw new InvalidOperationException("bad stuffing: " + Fake.Hex(wire));
                i++;
            }
        }
        byte hdr = body[0], addr = body[1], chk = body[2];
        int len = (body[3] << 8) | body[4];
        var payload = body.Skip(5).ToArray();
        if ((hdr & 0xF0) != 0xE0) throw new InvalidOperationException("bad hdr " + hdr.ToString("X2"));
        if (payload.Length != len) throw new InvalidOperationException($"length {len} but {payload.Length} payload bytes");
        int sum = hdr + addr + body[3] + body[4] + payload.Sum(b => (int)b);
        if ((byte)sum != chk) throw new InvalidOperationException($"bad checksum {chk:X2}, expected {(byte)sum:X2}");
        return (hdr, addr, payload);
    }
}

/// <summary>One fake controller: memory, card table at 080000, function register, status block, event queue.</summary>
public sealed class FakeController(byte address)
{
    public const int CardTable = 0x080000;
    public const int StatusAddress = 0x028010;
    public const int FunctionRegister = 0x028040;

    private readonly Lock _lock = new();
    private readonly List<Frame> _frames = [];
    private readonly Dictionary<int, byte> _memory = [];
    private readonly Queue<(DateTime Time, int Reader, int Code, int Rfid)> _events = new();
    private List<(DateTime Time, int Reader, int Code, int Rfid)> _pending = [];
    private int? _lastToggle;

    public byte Address { get; } = address;

    /// <summary>False: no reply at all (timeout).</summary>
    public volatile bool Online = true;

    /// <summary>Requests for which no reply is sent (timeout).</summary>
    public Func<Frame, bool>? NoReplyWhen { get; set; }

    /// <summary>Requests answered with a wrong checksum (protocol error).</summary>
    public Func<Frame, bool>? BadChecksumWhen { get; set; }

    /// <summary>Memory writes in the card table are acknowledged but not stored (verify fails).</summary>
    public bool IgnoreCardWrites { get; set; }

    /// <summary>Overrides the find-card reply: RFID -> record address (null = use the card table).</summary>
    public Func<int, int?>? FindResult { get; set; }

    /// <summary>A poll with no events is answered with ACK instead of the 7 header bytes.</summary>
    public bool AckEmptyPolls { get; set; }

    /// <summary>Status block bytes 0-31 (byte 0 = FC, 2 relay, 3 disabled, 5 held open, 22-26 last card).</summary>
    public byte[] Status { get; } = Init();

    public string Model { get; set; } = "POP7";
    public DateTime ClockValue { get; set; } = DateTime.Now;
    public DateTime? ClockSetTo { get; private set; }
    public List<byte> ClearedTables { get; } = [];

    public List<Frame> Frames { get { lock (_lock) return [.. _frames]; } }
    public List<string> Payloads => Frames.Select(f => f.Hex).ToList();
    public void ClearFrames() { lock (_lock) _frames.Clear(); }

    private static byte[] Init()
    {
        var s = new byte[32];
        s[0] = 0xFC;
        return s;
    }

    public byte Relay { get => Status[2]; set => Status[2] = value; }
    public byte Disabled { get => Status[3]; set => Status[3] = value; }
    public byte Held { get => Status[5]; set => Status[5] = value; }

    /// <summary>Last card read: bytes 22-26 = 00, RFID (3 bytes), reader.</summary>
    public void SetLastCard(int rfid, int reader)
    {
        lock (_lock)
        {
            Status[22] = 0;
            Status[23] = (byte)(rfid >> 16);
            Status[24] = (byte)(rfid >> 8);
            Status[25] = (byte)rfid;
            Status[26] = (byte)reader;
        }
    }

    public void AddEvent(DateTime time, int reader, int code, int rfid)
    {
        lock (_lock) _events.Enqueue((time, reader, code, rfid));
    }

    public int QueuedEvents { get { lock (_lock) return _events.Count + _pending.Count; } }

    /// <summary>Puts the given cards (24-byte records) into the card table, sorted by RFID.</summary>
    public void LoadCards(params byte[][] records)
    {
        lock (_lock)
        {
            ClearCards();
            int off = 0;
            foreach (var r in records.OrderBy(r => (r[0] << 16) | (r[1] << 8) | r[2]))
            {
                WriteMem(CardTable + off, r);
                off += 24;
            }
        }
    }

    public byte[] Read(int address, int length)
    {
        lock (_lock) return ReadMem(address, length);
    }

    /// <summary>The card table records up to the first empty record.</summary>
    public List<byte[]> Cards()
    {
        lock (_lock)
        {
            var list = new List<byte[]>();
            for (int i = 0; i < 3008; i++)
            {
                var r = ReadMem(CardTable + i * 24, 24);
                if (r[0] == 0 && r[1] == 0 && r[2] == 0) break;
                list.Add(r);
            }
            return list;
        }
    }

    /// <summary>Answers one request; null = no reply.</summary>
    internal byte[]? Handle(byte hdr, Frame f)
    {
        lock (_lock)
        {
            _frames.Add(f);
            if (!Online || (NoReplyWhen?.Invoke(f) ?? false)) return null;
            var data = Execute(f.Payload);
            if (BadChecksumWhen?.Invoke(f) ?? false)
                return data == null ? [hdr, Address, 0x00, 0x01, 0x00] : [hdr, Address, (byte)(Checksum(data) ^ 0x55), (byte)data.Length, .. data];
            return data == null ? [hdr, Address, 0xFC] : DataReply(hdr, data);
        }
    }

    private byte[] DataReply(byte hdr, byte[] data)
    {
        byte chk = Checksum(data);
        if (chk == 0xFC) chk = 0xFD;
        return [hdr, Address, chk, (byte)data.Length, .. data];
    }

    private static byte Checksum(byte[] data) => (byte)((data.Length + data.Sum(b => (int)b)) & 0xFF);

    /// <summary>Returns reply data, or null for ACK.</summary>
    private byte[]? Execute(byte[] p)
    {
        switch (p[0])
        {
            case 0x03:
                ClearedTables.Add(p[1]);
                if (p[1] == 0x01) ClearCards();
                return null;
            case 0x04:
                ClockSetTo = new DateTime(2000 + p[2], p[3], p[4], p[5], p[6], p[7]);
                ClockValue = ClockSetTo.Value;
                return null;
            case 0x05:
            {
                int addr = (p[1] << 16) | (p[2] << 8) | p[3];
                int len = (p[4] << 8) | p[5];
                var data = p.AsSpan(6, len).ToArray();
                if (addr == FunctionRegister && len == 2) Function(data[0], data[1]);
                else if (IgnoreCardWrites && addr >= CardTable) { }
                else WriteMem(addr, data);
                return null;
            }
            case 0x06:
            {
                int addr = (p[1] << 16) | (p[2] << 8) | p[3];
                int len = (p[4] << 8) | p[5];
                return ReadMem(addr, len);
            }
            case 0x07:
                return Poll(p[1]);
            case 0x08:
            {
                int rfid = (p[1] << 16) | (p[2] << 8) | p[3];
                if (FindResult?.Invoke(rfid) is { } forced)
                    return [(byte)(forced >> 16), (byte)(forced >> 8), (byte)forced];
                for (int i = 0; i < 3008; i++)
                {
                    var r = ReadMem(CardTable + i * 24, 3);
                    int n = (r[0] << 16) | (r[1] << 8) | r[2];
                    if (n == 0) break;
                    if (n == rfid)
                    {
                        int a = CardTable + i * 24;
                        return [(byte)(a >> 16), (byte)(a >> 8), (byte)a];
                    }
                }
                return [0xFF, 0xFF, 0xFF];
            }
            default:
                return null;
        }
    }

    /// <summary>Event poll with the flag rule: the same batch is returned until bit 4 toggles (confirm).</summary>
    private byte[]? Poll(byte flags)
    {
        int toggle = flags & 0x10;
        bool fresh = (flags & 0x20) != 0;
        if (!fresh && _lastToggle != null && toggle != _lastToggle) _pending = [];
        _lastToggle = toggle;
        if (_pending.Count == 0)
            while (_pending.Count < 8 && _events.Count > 0) _pending.Add(_events.Dequeue());
        if (_pending.Count == 0 && AckEmptyPolls) return null;
        var data = new List<byte>(Status.AsSpan(0, 7).ToArray());
        foreach (var e in _pending)
        {
            data.AddRange(Fake.PackTime(e.Time, e.Reader));
            data.Add((byte)e.Code);
            data.Add((byte)(e.Rfid >> 16));
            data.Add((byte)(e.Rfid >> 8));
            data.Add((byte)e.Rfid);
        }
        return [.. data];
    }

    private void Function(byte door, byte func)
    {
        byte bit = (byte)(1 << (door - 1));
        switch (func)
        {
            case 0x01: Relay |= bit; break;
            case 0x02: Relay |= bit; Held |= bit; break;
            case 0x03: Relay &= (byte)~bit; Held &= (byte)~bit; break;
            case 0x07: Disabled &= (byte)~bit; break;
            case 0x08: Disabled |= bit; break;
        }
    }

    private void ClearCards()
    {
        foreach (var k in _memory.Keys.Where(k => k >= CardTable).ToList()) _memory.Remove(k);
    }

    private void WriteMem(int address, byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            int a = address + i;
            if (a >= StatusAddress && a < StatusAddress + 32) Status[a - StatusAddress] = data[i];
            else _memory[a] = data[i];
        }
    }

    private byte[] ReadMem(int address, int length)
    {
        var r = new byte[length];
        var clock = Fake.PackTime(ClockValue, 0);
        var model = Encoding.ASCII.GetBytes(Model.PadRight(4)[..4]);
        for (int i = 0; i < length; i++)
        {
            int a = address + i;
            if (a >= StatusAddress && a < StatusAddress + 32)
            {
                int o = a - StatusAddress;
                r[i] = o switch
                {
                    >= 10 and <= 13 => clock[o - 10],
                    >= 16 and <= 19 => model[o - 16],
                    _ => Status[o],
                };
            }
            else r[i] = _memory.GetValueOrDefault(a);
        }
        return r;
    }
}
