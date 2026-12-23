using System.Net.WebSockets;
using System.Text;

namespace ShopOrders.Client;

// Call from the UI thread: awaits resume there, so events can update controls directly.
public sealed class OrderClient
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;

    public event Action<string>? MessageReceived;
    public event Action<string>? StatusChanged;

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    // Connects and keeps reconnecting until DisconnectAsync is called.
    public async Task RunAsync(Uri uri)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var delay = 1;

        while (!cts.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            try
            {
                StatusChanged?.Invoke("Connecting...");
                await socket.ConnectAsync(uri, cts.Token);
                _socket = socket;
                delay = 1;
                StatusChanged?.Invoke("Connected");
                await ReceiveAsync(socket, cts.Token);
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested) StatusChanged?.Invoke("Error: " + ex.Message);
            }
            finally { _socket = null; }

            if (cts.IsCancellationRequested) break;
            StatusChanged?.Invoke($"Reconnecting in {delay}s...");
            try { await Task.Delay(TimeSpan.FromSeconds(delay), cts.Token); }
            catch (OperationCanceledException) { break; }
            delay = Math.Min(delay * 2, 30);
        }

        _cts = null;
        StatusChanged?.Invoke("Disconnected");
    }

    private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();

        while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            var result = await socket.ReceiveAsync(buffer, token);
            if (result.MessageType == WebSocketMessageType.Close) return;

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;

            MessageReceived?.Invoke(Encoding.UTF8.GetString(message.ToArray()));
            message.SetLength(0);
        }
    }

    public async Task SendAsync(string text)
    {
        var socket = _socket;
        if (socket?.State != WebSocketState.Open) throw new InvalidOperationException("Not connected.");

        await _sendLock.WaitAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally { _sendLock.Release(); }
    }

    public async Task DisconnectAsync()
    {
        var cts = _cts;
        var socket = _socket;

        if (socket?.State == WebSocketState.Open)
        {
            await _sendLock.WaitAsync();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token);
            }
            catch (Exception) { /* the connection is going away anyway */ }
            finally { _sendLock.Release(); }
        }

        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { /* already stopped */ }
    }
}
