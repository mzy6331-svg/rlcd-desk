using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class SocketPeer(WebSocket socket)
{
    private readonly SemaphoreSlim sendLock = new(1);
    public async Task Send(byte[] bytes, WebSocketMessageType type, CancellationToken ct)
    {
        await sendLock.WaitAsync(ct);
        try { if (socket.State == WebSocketState.Open) await socket.SendAsync(bytes, type, true, ct); }
        finally { sendLock.Release(); }
    }
    public Task Json(object value, CancellationToken ct) => Send(JsonSerializer.SerializeToUtf8Bytes(value, Program.JsonOptions), WebSocketMessageType.Text, ct);
    public static async Task<(WebSocketMessageType Type, byte[] Data)?> Receive(WebSocket socket, CancellationToken ct)
    {
        using var result = new MemoryStream();
        var buffer = new byte[16384]; WebSocketReceiveResult chunk;
        do
        {
            chunk = await socket.ReceiveAsync(buffer, ct);
            if (chunk.MessageType == WebSocketMessageType.Close) return null;
            if (result.Length + chunk.Count > 1024 * 1024) throw new InvalidDataException("WebSocket 消息过大。");
            result.Write(buffer, 0, chunk.Count);
        } while (!chunk.EndOfMessage);
        return (chunk.MessageType, result.ToArray());
    }
}
