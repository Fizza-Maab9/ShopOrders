using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

var app = WebApplication.CreateBuilder(args).Build();

// SQLite database: one row for each order.
var database = $"Data Source={Environment.GetEnvironmentVariable("DB_PATH") ?? Path.Combine(app.Environment.ContentRootPath, "orders.db")}";
RunSql("CREATE TABLE IF NOT EXISTS Orders (Id TEXT PRIMARY KEY, Json TEXT NOT NULL)");
// One save or history load at a time, so a new window never gets old data after new data.
var ordersLock = new SemaphoreSlim(1, 1);
var clients = new ConcurrentDictionary<WebSocket, SemaphoreSlim>();
app.UseWebSockets();

app.Map("/ws", async (HttpContext context) =>
{
    if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var gate = new SemaphoreSlim(1, 1);
    var buffer = new byte[64 * 1024];
    var length = 0;
    try
    {
        await ordersLock.WaitAsync();
        try
        {
            // Send saved orders to the window that just connected.
            foreach (var saved in LoadOrders())
                await SendAsync(socket, gate, saved);
            clients[socket] = gate;
        }
        finally { ordersLock.Release(); }

        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), context.RequestAborted);
            if (result.MessageType == WebSocketMessageType.Close) break;
            length += result.Count;
            if (!result.EndOfMessage)
            {
                if (length == buffer.Length) break; // message too large
                continue;
            }
            var data = buffer.AsSpan(0, length).ToArray();
            length = 0;
            await ordersLock.WaitAsync();
            try
            {
                SaveOrder(data);
                await Task.WhenAll(clients.Select(c => SendAsync(c.Key, c.Value, data)));
            }
            finally { ordersLock.Release(); }
        }
        if (socket.State == WebSocketState.CloseReceived)
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
    }
    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
    finally { clients.TryRemove(socket, out _); }
});

var port = Environment.GetEnvironmentVariable("PORT");
app.Run(port is null ? "http://localhost:5000" : $"http://0.0.0.0:{port}");

void RunSql(string sql, params (string Name, string Value)[] values)
{
    using var connection = new SqliteConnection(database);
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
    command.ExecuteNonQuery();
}

void SaveOrder(byte[] data)
{
    var json = Encoding.UTF8.GetString(data);
    string? id;
    try
    {
        using var document = JsonDocument.Parse(json);
        id = document.RootElement.GetProperty("Id").GetString();
    }
    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return; }
    if (id is null) return;

    RunSql("INSERT INTO Orders (Id, Json) VALUES ($id, $json) ON CONFLICT(Id) DO UPDATE SET Json = $json",
        ("$id", id), ("$json", json));
}

List<byte[]> LoadOrders()
{
    using var connection = new SqliteConnection(database);
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText = "SELECT Json FROM Orders ORDER BY rowid";
    using var reader = command.ExecuteReader();
    var orders = new List<byte[]>();
    while (reader.Read()) orders.Add(Encoding.UTF8.GetBytes(reader.GetString(0)));
    return orders;
}

static async Task SendAsync(WebSocket socket, SemaphoreSlim gate, byte[] data)
{
    await gate.WaitAsync();
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (socket.State == WebSocketState.Open)
            await socket.SendAsync(data, WebSocketMessageType.Text, true, timeout.Token);
    }
    catch (Exception) { socket.Abort(); }
    finally { gate.Release(); }
}
