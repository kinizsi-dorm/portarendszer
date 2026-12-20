namespace Jantar.Driver.Tests;

/// <summary>
/// In-memory <see cref="ISerialLink"/>: records every written frame and answers each write with the next
/// scripted reply. A write with nothing scripted gets no reply, so the client times out.
/// </summary>
public sealed class FakeSerialLink : ISerialLink
{
    private readonly Queue<Func<byte[], byte[]?>> _script = new();
    private readonly Queue<byte> _input = new();

    public List<byte[]> Written { get; } = [];
    public List<TimeSpan> ReadTimeouts { get; } = [];
    public int DiscardCount { get; private set; }
    public bool FailWrites { get; set; }
    public bool IsOpen { get; private set; }

    public IEnumerable<byte[]> Payloads => Written.Select(Frames.Payload);

    public void Open() => IsOpen = true;
    public void Close() => IsOpen = false;
    public void Dispose() => Close();

    public void DiscardInput()
    {
        DiscardCount++;
        _input.Clear();
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (FailWrites)
            throw new JantarPortException("Fake port gone.");
        var frame = data.ToArray();
        Written.Add(frame);
        var reply = _script.Count > 0 ? _script.Dequeue()(frame) : null;
        foreach (byte b in reply ?? [])
            _input.Enqueue(b);
    }

    public int ReadByte(TimeSpan timeout)
    {
        ReadTimeouts.Add(timeout);
        return _input.Count > 0 ? _input.Dequeue() : -1;
    }

    /// <summary>Puts stale bytes into the input buffer (the client must discard them).</summary>
    public void Inject(params byte[] bytes)
    {
        foreach (byte b in bytes)
            _input.Enqueue(b);
    }

    public FakeSerialLink Reply(Func<byte[], byte[]?> responder)
    {
        _script.Enqueue(responder);
        return this;
    }

    public FakeSerialLink ReplyAck() => Reply(f => [Frames.Hdr(f), Frames.Addr(f), 0xFC]);

    public FakeSerialLink ReplyData(params byte[] data) => Reply(f => DataReply(Frames.Hdr(f), Frames.Addr(f), data));

    public FakeSerialLink ReplyRaw(params byte[] wire) => Reply(_ => wire);

    public FakeSerialLink NoReply() => Reply(_ => null);

    /// <summary><c>hdr addr chk len data</c>, chk = (len + sum(data)) AND FF XOR crypt, FC sent as FD.</summary>
    public static byte[] DataReply(byte hdr, byte addr, byte[] data, byte crypt = 0)
    {
        byte chk = (byte)(((data.Length + data.Sum(b => (int)b)) & 0xFF) ^ crypt);
        if (chk == 0xFC)
            chk = 0xFD;
        return [hdr, addr, chk, (byte)data.Length, .. data];
    }
}
