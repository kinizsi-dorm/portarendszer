namespace GateEmulator;

/// <summary>One request of the server, without the CC stuffing.</summary>
public sealed record Request(byte Hdr, byte Address, byte[] Payload);

/// <summary>
/// Finds complete requests in the byte stream: <c>CC hdr addr chk Lhi Llo payload</c>, where every CC after
/// the start byte is sent twice. A damaged frame is dropped; a single CC always starts a new frame.
/// </summary>
public sealed class RequestParser
{
    private const byte Start = 0xCC;
    private const int HeaderSize = 5;
    private const int MaxPayload = 1024;

    private readonly List<byte> _body = [];
    private bool _inFrame;
    private bool _startSeen; // the last byte was a CC inside a frame

    /// <summary>Takes the next byte; returns the request when it completes a valid frame.</summary>
    public Request? Add(byte b)
    {
        if (!_inFrame)
        {
            if (b == Start) Begin();
            return null;
        }
        if (_startSeen)
        {
            _startSeen = false;
            if (b != Start) Begin(); // the CC was not doubled: it started a new frame
        }
        else if (b == Start)
        {
            _startSeen = true;
            return null;
        }

        _body.Add(b);
        if (_body.Count < HeaderSize) return null;
        int length = (_body[3] << 8) | _body[4];
        if (length is 0 or > MaxPayload)
        {
            _inFrame = false;
            return null;
        }
        if (_body.Count < HeaderSize + length) return null;

        _inFrame = false;
        var payload = _body.Skip(HeaderSize).ToArray();
        int sum = _body[0] + _body[1] + _body[3] + _body[4] + payload.Sum(x => x);
        bool valid = (_body[0] & 0xF0) == 0xE0 && (byte)sum == _body[2];
        return valid ? new Request(_body[0], _body[1], payload) : null;
    }

    private void Begin()
    {
        _inFrame = true;
        _startSeen = false;
        _body.Clear();
    }
}
