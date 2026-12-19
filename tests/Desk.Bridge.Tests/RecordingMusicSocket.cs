using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

// Capture JSON control messages; audio is counted without playback or storage.
sealed class RecordingMusicSocket : WebSocket
{
    public Channel<JsonElement> Messages { get; } = Channel.CreateUnbounded<JsonElement>();
    public long AudioBytes { get; private set; }
    public override WebSocketCloseStatus? CloseStatus => null;
    public override string? CloseStatusDescription => null;
    public override WebSocketState State => WebSocketState.Open;
    public override string? SubProtocol => null;
    public override void Abort() { }
    public override void Dispose() { }
    public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken ct) => Task.CompletedTask;
    public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken ct) => Task.CompletedTask;
    public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct) => throw new NotSupportedException();
    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (type == WebSocketMessageType.Binary) { AudioBytes += buffer.Count; return Task.CompletedTask; }
        using var doc = JsonDocument.Parse(buffer.AsMemory());
        Messages.Writer.TryWrite(doc.RootElement.Clone());
        return Task.CompletedTask;
    }
}
