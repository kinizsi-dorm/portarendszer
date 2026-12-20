using System.IO.Ports;

namespace Jantar.Driver;

/// <summary>Byte transport to the RS-485 bus. The real one is <see cref="SerialLink"/>; tests use a fake.</summary>
public interface ISerialLink : IDisposable
{
    bool IsOpen { get; }

    /// <exception cref="JantarPortException">The port cannot be opened.</exception>
    void Open();

    void Close();

    void DiscardInput();

    /// <exception cref="JantarPortException">The port cannot be written.</exception>
    void Write(ReadOnlySpan<byte> data);

    /// <summary>Returns the next received byte, or -1 when none arrives within <paramref name="timeout"/>.</summary>
    /// <exception cref="JantarPortException">The port is closed or gone.</exception>
    int ReadByte(TimeSpan timeout);
}

/// <summary>The real port: 19200 baud, 8 data bits, no parity, 1 stop bit, no handshake, DTR and RTS on.</summary>
public sealed class SerialLink : ISerialLink
{
    private readonly SerialPort _port;

    public SerialLink(string portName)
    {
        _port = new SerialPort(portName, 19200, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = true,
            RtsEnable = true,
        };
    }

    public bool IsOpen => _port.IsOpen;

    public void Open()
    {
        if (_port.IsOpen)
            return;
        try
        {
            _port.Open();
        }
        catch (Exception ex) when (IsPortError(ex) || ex is ArgumentException)
        {
            throw new JantarPortException($"Cannot open {_port.PortName}: {ex.Message}", ex);
        }
    }

    public void Close()
    {
        try
        {
            _port.Close();
        }
        catch (Exception ex) when (IsPortError(ex))
        {
            // The port is already gone; there is nothing left to close.
        }
    }

    public void DiscardInput()
    {
        try
        {
            _port.DiscardInBuffer();
        }
        catch (Exception ex) when (IsPortError(ex))
        {
            throw new JantarPortException($"{_port.PortName} lost: {ex.Message}", ex);
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        try
        {
            _port.Write(data.ToArray(), 0, data.Length);
        }
        catch (Exception ex) when (IsPortError(ex) || ex is TimeoutException)
        {
            throw new JantarPortException($"Cannot write to {_port.PortName}: {ex.Message}", ex);
        }
    }

    public int ReadByte(TimeSpan timeout)
    {
        int ms = (int)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 1, int.MaxValue);
        try
        {
            if (_port.ReadTimeout != ms)
                _port.ReadTimeout = ms;
            return _port.ReadByte();
        }
        catch (TimeoutException)
        {
            return -1;
        }
        catch (Exception ex) when (IsPortError(ex))
        {
            throw new JantarPortException($"Cannot read from {_port.PortName}: {ex.Message}", ex);
        }
    }

    public void Dispose() => _port.Dispose();

    private static bool IsPortError(Exception ex) =>
        ex is IOException or InvalidOperationException or UnauthorizedAccessException;
}
