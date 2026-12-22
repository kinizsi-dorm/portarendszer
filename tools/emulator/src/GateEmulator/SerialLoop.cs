using System.IO.Ports;

namespace GateEmulator;

/// <summary>Owns the COM port: reads requests on its own thread and sends the controllers' replies.</summary>
public sealed class SerialLoop(Controller[] controllers, Action<string> log)
{
    /// <summary>The real controllers answer after 16-80 ms; the server waits 300 ms.</summary>
    private const int ReplyDelayMs = 20;

    private SerialPort? _port;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _connected;
    private volatile string? _error;

    public bool Connected => _connected;

    /// <summary>Why the port is not open; null when it is open or was closed by the user.</summary>
    public string? Error => _error;

    public void Connect(string portName)
    {
        Disconnect();
        _error = null;
        try
        {
            _port = new SerialPort(portName, 19200, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None,
                DtrEnable = true,
                RtsEnable = true,
                ReadTimeout = 200,
                WriteTimeout = 1000,
            };
            _port.Open();
            _port.DiscardInBuffer();
        }
        catch (Exception ex)
        {
            _port?.Dispose();
            _port = null;
            _error = ex.Message;
            log($"{portName} cannot be opened: {ex.Message}");
            return;
        }
        _stop = false;
        _connected = true;
        log($"{portName} opened");
        var port = _port;
        _thread = new Thread(() => Run(port)) { IsBackground = true, Name = "SerialLoop" };
        _thread.Start();
    }

    public void Disconnect()
    {
        if (_port == null) return;
        _stop = true;
        _thread?.Join(2000);
        _port.Dispose();
        if (_connected) log($"{_port.PortName} closed");
        _connected = false;
        _port = null;
    }

    private void Run(SerialPort port)
    {
        var parser = new RequestParser();
        var buffer = new byte[256];
        while (!_stop)
        {
            try
            {
                int n = port.Read(buffer, 0, buffer.Length);
                for (int i = 0; i < n; i++)
                {
                    if (parser.Add(buffer[i]) is not { } request) continue;
                    var reply = controllers.FirstOrDefault(c => c.Address == request.Address)?.Handle(request);
                    if (reply == null) continue;
                    Thread.Sleep(ReplyDelayMs);
                    port.Write(reply, 0, reply.Length);
                }
            }
            catch (TimeoutException)
            {
                // Nothing to read, or the server does not take the reply: go on.
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                _connected = false;
                log($"{port.PortName} lost: {ex.Message}");
                return;
            }
        }
    }
}
