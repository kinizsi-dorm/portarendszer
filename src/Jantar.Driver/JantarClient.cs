using System.Diagnostics;

namespace Jantar.Driver;

/// <summary>Values written to the function register (028040), one door per frame.</summary>
public enum DoorFunction : byte
{
    Pulse = 0x01,
    HoldOpen = 0x02,
    Normal = 0x03,
    EnableReader = 0x07,
    DisableReader = 0x08,
    Activate = 0x0F,
}

/// <summary>
/// Driver trace: level 1 = errors, 3 = commands and writes, 10 = raw wire bytes of every frame.
/// </summary>
public delegate void DriverLog(int level, string message);

/// <summary>
/// Talks to the Jantar controllers on one bus: one request at a time, no retries; every failure throws.
/// </summary>
public sealed class JantarClient
{
    private const byte CmdClear = 0x03;
    private const byte CmdClock = 0x04;
    private const byte CmdWrite = 0x05;
    private const byte CmdRead = 0x06;
    private const byte CmdEvents = 0x07;
    private const byte CmdFind = 0x08;

    private const int FunctionRegister = 0x028040;
    private const int LastCardAddress = 0x028026;
    private const int CardTableStart = 0x080000;
    private const int CardTableEnd = 0x091A00;
    private const int MaxReadLength = 71;
    private const byte InitialFlags = 0x20;

    private readonly ISerialLink _link;
    private readonly byte _cryptByte;
    private readonly int _replyTimeoutMs;
    private readonly DriverLog? _log;
    private readonly Func<DateTime> _now;
    private readonly Lock _sync = new();
    private readonly byte[] _flags = new byte[256];
    private int _seq;

    public JantarClient(ISerialLink link, byte cryptByte = 0, int replyTimeoutMs = 300, DriverLog? log = null)
        : this(link, cryptByte, replyTimeoutMs, log, () => DateTime.Now)
    {
    }

    /// <summary>Test constructor: <paramref name="now"/> supplies the clock used to decode packed times.</summary>
    internal JantarClient(ISerialLink link, byte cryptByte, int replyTimeoutMs, DriverLog? log, Func<DateTime> now)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(replyTimeoutMs);
        _link = link;
        _cryptByte = cryptByte;
        _replyTimeoutMs = replyTimeoutMs;
        _log = log;
        _now = now;
        Array.Fill(_flags, InitialFlags);
    }

    /// <summary>Generic request: returns the reply data, empty for ACK.</summary>
    public byte[] Execute(byte controller, ReadOnlySpan<byte> payload) => Run(controller, payload, data => data);

    /// <summary><c>03 t</c>: clear table t.</summary>
    public void ClearTable(byte controller, byte table) => Run(controller, [CmdClear, table], ExpectAck);

    /// <summary><c>04 33 YY MM DD hh mm ss DW</c>, DW 0 = Sunday.</summary>
    public void SetClock(byte controller, DateTime localTime)
    {
        if (localTime.Year < 2000 || localTime.Year > 2255)
            throw new ArgumentOutOfRangeException(nameof(localTime), localTime, "Year must be 2000-2255.");
        Run(controller,
        [
            CmdClock, 0x33,
            (byte)(localTime.Year - 2000), (byte)localTime.Month, (byte)localTime.Day,
            (byte)localTime.Hour, (byte)localTime.Minute, (byte)localTime.Second,
            (byte)localTime.DayOfWeek,
        ], ExpectAck);
    }

    /// <summary><c>05 A2 A1 A0 L1 L0 data</c>: write the bytes at the address.</summary>
    public void WriteMemory(byte controller, int address, ReadOnlySpan<byte> data)
    {
        CheckAddress(address);
        if (data.Length > 0xFFFF - 6)
            throw new ArgumentOutOfRangeException(nameof(data), data.Length, "Write data too long for one frame.");
        var payload = new byte[6 + data.Length];
        payload[0] = CmdWrite;
        PutAddressAndLength(payload, address, data.Length);
        data.CopyTo(payload.AsSpan(6));
        Run(controller, payload, ExpectAck);
    }

    /// <summary><c>06 A2 A1 A0 L1 L0</c>: read 1-71 bytes at the address.</summary>
    public byte[] ReadMemory(byte controller, int address, int length)
    {
        CheckAddress(address);
        if (length < 1 || length > MaxReadLength)
            throw new ArgumentOutOfRangeException(nameof(length), length, "Read length must be 1-71.");
        var payload = new byte[6];
        payload[0] = CmdRead;
        PutAddressAndLength(payload, address, length);
        return Run(controller, payload, data => data.Length == length
            ? data
            : throw new JantarProtocolException($"Read reply has {data.Length} bytes instead of {length}."));
    }

    /// <summary><c>08 C2 C1 C0</c>: address of the card's record in the card table, or null when not found.</summary>
    public int? FindCard(byte controller, int rfid)
    {
        if (rfid < 0 || rfid > 0xFFFFFF)
            throw new ArgumentOutOfRangeException(nameof(rfid), rfid, "RFID number must fit in 3 bytes.");
        return Run(controller, [CmdFind, (byte)(rfid >> 16), (byte)(rfid >> 8), (byte)rfid], data =>
        {
            if (data.Length != 3)
                throw new JantarProtocolException($"Find reply has {data.Length} bytes instead of 3.");
            int address = (data[0] << 16) | (data[1] << 8) | data[2];
            bool valid = address >= CardTableStart && address <= CardTableEnd
                && (address - CardTableStart) % CardRecord.Size == 0;
            return valid ? address : (int?)null;
        });
    }

    /// <summary>
    /// <c>07 flags</c>: poll the controller's events. When the reply has no events the flags go back to 20;
    /// after storing the events call <see cref="ConfirmEvents"/>, otherwise the next poll returns them again.
    /// An event with an impossible time is logged (level 1) and returned with <see cref="EventRecord.ZeroTime"/>.
    /// </summary>
    public EventBatch GetEvents(byte controller)
    {
        lock (_sync)
        {
            byte flags = (byte)((_flags[controller] & 0x30) | 0x40);
            var batch = Run(controller, [CmdEvents, flags], data =>
            {
                var parsed = EventBatch.Parse(data, _now());
                for (int i = 0; i < parsed.Events.Count; i++)
                    if (parsed.Events[i].Time == EventRecord.ZeroTime)
                        _log?.Invoke(1, $"ctrl {controller} event with invalid time, taken with zero time: "
                            + FrameCodec.Hex(data.AsSpan(EventBatch.HeaderSize + i * EventRecord.Size, EventRecord.Size)));
                return parsed;
            });
            if (batch.Events.Count == 0)
                _flags[controller] = InitialFlags;
            return batch;
        }
    }

    /// <summary>Tells the controller (with the next poll) that the last batch is stored. Sends nothing.</summary>
    public void ConfirmEvents(byte controller)
    {
        lock (_sync)
            _flags[controller] = (byte)((_flags[controller] & 0xDF) ^ 0x10);
    }

    /// <summary><c>05 02 80 40 00 02 door func</c>.</summary>
    public void ExecuteFunction(byte controller, byte door, DoorFunction f) =>
        WriteMemory(controller, FunctionRegister, [door, (byte)f]);

    /// <summary><c>06 02 80 10 00 20</c>: the 32-byte status block.</summary>
    public StatusBlock ReadStatus(byte controller)
    {
        var payload = new byte[6];
        payload[0] = CmdRead;
        PutAddressAndLength(payload, StatusBlock.Address, StatusBlock.Size);
        return Run(controller, payload, data => StatusBlock.Parse(data, _now()));
    }

    /// <summary><c>05 02 80 26 00 05 00 00 00 00 00</c>: clear the last card read.</summary>
    public void ClearLastCard(byte controller) => WriteMemory(controller, LastCardAddress, new byte[5]);

    private static byte[] ExpectAck(byte[] data) => data.Length == 0
        ? data
        : throw new JantarProtocolException($"Expected ACK, got {data.Length} data bytes.");

    private static void CheckAddress(int address)
    {
        if (address < 0 || address > 0xFFFFFF)
            throw new ArgumentOutOfRangeException(nameof(address), address, "Address must fit in 3 bytes.");
    }

    private static void PutAddressAndLength(byte[] payload, int address, int length)
    {
        payload[1] = (byte)(address >> 16);
        payload[2] = (byte)(address >> 8);
        payload[3] = (byte)address;
        payload[4] = (byte)(length >> 8);
        payload[5] = (byte)length;
    }

    /// <summary>
    /// One request under the lock: send, receive, <paramref name="parse"/> the reply data, log.
    /// A protocol error from <paramref name="parse"/> is logged like any other reply error.
    /// </summary>
    private T Run<T>(byte controller, ReadOnlySpan<byte> payload, Func<byte[], T> parse)
    {
        if (payload.IsEmpty)
            throw new ArgumentException("Payload must contain at least the command byte.", nameof(payload));

        lock (_sync)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                byte[] data = SendReceive(controller, payload);
                T result = parse(data);
                bool emptyPoll = payload[0] == CmdEvents && data.Length <= EventBatch.HeaderSize;
                if (_log != null && !emptyPoll)
                    _log(3, $"{Describe(controller, payload)} {(data.Length == 0 ? "ACK" : "-> " + FrameCodec.Hex(data))} {watch.ElapsedMilliseconds} ms");
                return result;
            }
            catch (JantarException ex) when (_log != null)
            {
                string kind = ex switch
                {
                    JantarTimeoutException => "TIMEOUT",
                    JantarPortException => "PORT ERROR",
                    _ => "PROTOCOL ERROR",
                };
                _log(1, $"{Describe(controller, payload)} {kind}: {ex.Message} {watch.ElapsedMilliseconds} ms");
                throw;
            }
        }
    }

    /// <summary>Writes one request frame and reads its reply; returns the reply data, empty for ACK.</summary>
    private byte[] SendReceive(byte controller, ReadOnlySpan<byte> payload)
    {
        _seq = (_seq + 1) % 15;
        byte hdr = (byte)(0xE0 | _seq);
        byte[] frame = FrameCodec.EncodeRequest(hdr, controller, payload, _cryptByte);

        _log?.Invoke(10, "TX " + FrameCodec.Hex(frame));
        _link.DiscardInput();
        _link.Write(frame);
        var watch = Stopwatch.StartNew(); // the whole reply must arrive within the timeout from the end of the write

        var reply = new byte[4 + FrameCodec.MaxReplyLength];
        int count = 0;
        try
        {
            Read(3);
            FrameCodec.CheckEcho(reply[0], reply[1], hdr, controller);
            if (reply[2] == FrameCodec.Ack)
                return [];
            Read(1);
            FrameCodec.CheckLength(reply[3]);
            Read(reply[3]);
            var data = reply.AsSpan(4, reply[3]);
            FrameCodec.CheckChecksum(reply[2], data, _cryptByte);
            return data.ToArray();
        }
        finally
        {
            _log?.Invoke(10, $"RX {(count == 0 ? "(nothing)" : FrameCodec.Hex(reply.AsSpan(0, count)))} {watch.ElapsedMilliseconds} ms");
        }

        void Read(int n)
        {
            for (int i = 0; i < n; i++)
            {
                double remaining = _replyTimeoutMs - watch.Elapsed.TotalMilliseconds;
                int b = remaining > 0 ? _link.ReadByte(TimeSpan.FromMilliseconds(remaining)) : -1;
                if (b < 0)
                    throw new JantarTimeoutException(
                        $"No complete reply from controller {controller} within {_replyTimeoutMs} ms ({count} bytes received).");
                reply[count++] = (byte)b;
            }
        }
    }

    /// <summary>Level-3 description of a request, for example <c>ctrl 3 WRITE 08211B 01 80 00 00 35 93</c>.</summary>
    private static string Describe(byte controller, ReadOnlySpan<byte> payload)
    {
        var args = payload[1..];
        string text = payload[0] switch
        {
            CmdClear => "CLEAR " + FrameCodec.Hex(args),
            CmdClock => "CLOCK " + FrameCodec.Hex(args),
            CmdWrite when args.Length >= 5 => $"{(Address(args) == FunctionRegister ? "FUNC" : "WRITE")} {Address(args):X6} {FrameCodec.Hex(args[5..])}",
            CmdRead when args.Length >= 5 => $"READ {Address(args):X6} len {(args[3] << 8) | args[4]}",
            CmdEvents => "POLL " + FrameCodec.Hex(args),
            CmdFind when args.Length == 3 => $"FIND {Address(args):X6}",
            _ => "CMD " + FrameCodec.Hex(payload),
        };
        return $"ctrl {controller} {text.TrimEnd()}";

        static int Address(ReadOnlySpan<byte> a) => (a[0] << 16) | (a[1] << 8) | a[2];
    }
}
