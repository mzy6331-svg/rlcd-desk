using System.Net.WebSockets;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class DoubaoConnection : IDisposable
{
    private readonly ClientWebSocket socket = new();
    private readonly SemaphoreSlim send = new(1);
    public string SessionId { get; } = Guid.NewGuid().ToString();
    public bool Open => socket.State == WebSocketState.Open;
    public async Task Connect(AgentOptions options, string instructions, CancellationToken ct, string roleName = "桌面助手")
    {
        if (options.AppId.Length == 0 || options.ProtectedToken.Length == 0) throw new InvalidDataException("请先保存豆包实时语音 App ID 和 Access Token。");
        socket.Options.SetRequestHeader("X-Api-App-Id", options.AppId);
        socket.Options.SetRequestHeader("X-Api-Access-Key", AgentConfiguration.Unprotect(options.ProtectedToken));
        socket.Options.SetRequestHeader("X-Api-Resource-Id", "volc.speech.dialog");
        // Public service identifier from the vendor authentication reference, not a user secret.
        socket.Options.SetRequestHeader("X-Api-App-Key", "PlgvMymc7f3tQnJ6");
        var request = Guid.NewGuid().ToString();
        socket.Options.SetRequestHeader("X-Api-Request-Id", request); socket.Options.SetRequestHeader("X-Api-Connect-Id", request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await socket.ConnectAsync(new Uri("wss://openspeech.bytedance.com/api/v3/realtime/dialogue"), timeout.Token);
        await Event(1, new { }, timeout.Token); await Expect(50, timeout.Token);
        var tts = new Dictionary<string, object> { ["audio_config"] = new { channel = 1, format = "pcm_s16le", sample_rate = 24000 } };
        if (options.Speaker.Length > 0) tts["speaker"] = options.Speaker;
        await Event(100, new {
            asr = new { format = "pcm", rate = 16000, bits = 16, channel = 1, extra = new { end_smooth_window_ms = 800 } },
            tts,
            dialog = new { bot_name = roleName, system_role = instructions, speaking_style = "简洁自然的中文，通常回答一到三句话。", extra = new { model = options.VoiceModel, input_mod = "audio" } }
        }, timeout.Token);
        await Expect(150, timeout.Token);
    }
    private async Task Expect(int id, CancellationToken ct)
    {
        var message = await Receive(ct);
        if (message.Event != id) throw new IOException($"豆包会话初始化失败（事件 {message.Event}），请检查配置。");
    }
    public Task Event(int id, object data, CancellationToken ct) => Send(DoubaoProtocol.Encode(id, SessionId, DoubaoProtocol.Json(data)), ct);
    public Task Audio(byte[] pcm16k, CancellationToken ct) => Send(DoubaoProtocol.Encode(200, SessionId, pcm16k, true), ct);
    private async Task Send(byte[] data, CancellationToken ct)
    {
        await send.WaitAsync(ct);
        try { await socket.SendAsync(data, WebSocketMessageType.Binary, true, ct); }
        finally { send.Release(); }
    }
    public async Task<DoubaoEvent> Receive(CancellationToken ct)
    {
        var message = await SocketPeer.Receive(socket, ct) ?? throw new IOException("豆包语音连接已断开。");
        if (message.Type != WebSocketMessageType.Binary) throw new InvalidDataException("豆包返回了非二进制响应。");
        var result = DoubaoProtocol.Decode(message.Data);
        if (result.Event is 51 or 153 or 599) throw new IOException($"豆包语音会话错误（事件 {result.Event}），请检查服务权限和模型配置。");
        if (result.Event >= 100 && result.SessionId != SessionId) throw new InvalidDataException("豆包响应会话不匹配。");
        return result;
    }
    public async Task Speak(string text, CancellationToken ct)
    {
        await Event(500, new { start = true, content = text, end = false }, ct);
        await Event(500, new { start = false, content = "", end = true }, ct);
    }
    public static async Task<byte[]> Test(AgentOptions options, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var connection = new DoubaoConnection();
        await connection.Connect(options, "你是中文桌面助手。", timeout.Token);
        await connection.Event(300, new { content = "你好，豆包实时语音连接成功。" }, timeout.Token);
        using var pcm = new MemoryStream();
        while (true)
        {
            var value = await connection.Receive(timeout.Token);
            if (value.Event == 352) { if (value.Payload.Length % 2 != 0 || pcm.Length + value.Payload.Length > 48000 * 20) throw new IOException("测试语音格式或长度异常。"); pcm.Write(value.Payload); }
            if (value.Event == 359) break;
        }
        if (pcm.Length == 0) throw new IOException("豆包未返回测试声音。");
        return CompatibleApi.Wave(pcm.ToArray(), 24000);
    }
    public void Dispose() { socket.Abort(); socket.Dispose(); }
}
