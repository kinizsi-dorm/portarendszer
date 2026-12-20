using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace JantarAC.Service.Web;

/// <summary>The one WebSocket /ws (server to browser only). Broadcast sends a message to every open socket.</summary>
public sealed class WsHub
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly ConcurrentDictionary<Guid, Client> _clients = new();

    /// <summary>Raised for every broadcast message (used by tests).</summary>
    public event Action<object>? Sent;

    public int Count => _clients.Count;

    public void Broadcast(object message)
    {
        Sent?.Invoke(message);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), Json);
        foreach (var c in _clients.Values) c.Enqueue(bytes);
    }

    /// <summary>Runs one connection until it closes. <paramref name="greeting"/> messages are sent first.</summary>
    public async Task RunAsync(WebSocket socket, IEnumerable<object> greeting, CancellationToken ct)
    {
        var client = new Client(socket);
        foreach (var m in greeting) client.Enqueue(JsonSerializer.SerializeToUtf8Bytes(m, m.GetType(), Json));
        var id = Guid.NewGuid();
        _clients[id] = client;
        try
        {
            var send = client.SendLoopAsync(ct);
            var buf = new byte[1024];
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var r = await socket.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
            }
            client.Complete();
            await send;
        }
        catch (Exception) { /* connection dropped */ }
        finally
        {
            _clients.TryRemove(id, out _);
            client.Complete();
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
                catch (Exception) { }
            }
        }
    }

    private sealed class Client(WebSocket socket)
    {
        private readonly System.Threading.Channels.Channel<byte[]> _queue =
            System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(500)
            { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest });

        public void Enqueue(byte[] m) => _queue.Writer.TryWrite(m);
        public void Complete() => _queue.Writer.TryComplete();

        public async Task SendLoopAsync(CancellationToken ct)
        {
            await foreach (var m in _queue.Reader.ReadAllAsync(ct))
                await socket.SendAsync(m, WebSocketMessageType.Text, true, ct);
        }
    }
}
