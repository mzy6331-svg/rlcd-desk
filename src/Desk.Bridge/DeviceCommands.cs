using System.Collections.Concurrent;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class DeviceCommands
{
    private SocketPeer? music;
    private readonly ConcurrentDictionary<string, (SocketPeer Peer, TaskCompletionSource<JsonElement> Done)> pending = new();
    public void AttachMusic(SocketPeer? peer) => Volatile.Write(ref music, peer);
    public void Result(SocketPeer peer, JsonElement value)
    {
        if (value.TryGetProperty("requestId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { } key && pending.TryGetValue(key, out var task) && task.Peer == peer && pending.TryRemove(key, out _)) task.Done.TrySetResult(value.Clone());
    }
    private async Task<JsonElement> Request(SocketPeer peer, Dictionary<string, object> request, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N"); var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        request["requestId"] = id; pending[id] = (peer, done); var received = false;
        try
        {
            await peer.Json(request, ct);
            var result = await done.Task.WaitAsync(TimeSpan.FromSeconds(12), ct);
            received = true;
            if (!result.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                throw new IOException(result.TryGetProperty("error", out var error) ? error.GetString() ?? "控制失败。" : "控制失败。");
            return result;
        }
        catch (TimeoutException) { throw new IOException("没有收到设备执行结果，暂不重试以避免重复操作。"); }
        finally
        {
            pending.TryRemove(id, out _);
            // A cancelled/expired search must not start a song when its network reply arrives late.
            if (!received && request.TryGetValue("action", out var action) && action is "searchPlay")
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                try { await peer.Json(new { v = 1, type = "command.cancel", requestId = id }, cancel.Token); }
                catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException or IOException or ObjectDisposedException) { }
            }
        }
    }
    public Task<JsonElement> Music(string action, object arguments, CancellationToken ct) => Request(Volatile.Read(ref music) ?? throw new IOException("网易云插件未连接，请打开网易云客户端。"),
        new() { ["v"] = 1, ["type"] = "command", ["action"] = action, ["args"] = arguments }, ct);
    public Task<JsonElement> Volume(SocketPeer peer, uint streamId, int value, CancellationToken ct) => Request(peer,
        new() { ["type"] = "device.volume", ["streamId"] = streamId, ["value"] = Math.Clamp(value, 0, 100) }, ct);
}
