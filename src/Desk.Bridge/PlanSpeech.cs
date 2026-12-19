using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

// Agent Plan uses its dedicated key and /plan/ routes, not OpenAI /audio endpoints.
public static class PlanSpeech
{
    public const string AsrUrl = "wss://openspeech.bytedance.com/api/v3/plan/sauc/bigmodel_async";
    public const string TtsUrl = "https://openspeech.bytedance.com/api/v3/plan/tts/unidirectional";
    public static string Key(AgentOptions options) => options.ProtectedPlanKey.Length > 0
        ? AgentConfiguration.Unprotect(options.ProtectedPlanKey) : throw new InvalidDataException("请先保存 Agent Plan 专属 API Key。");

    public static IOException ServiceError(int code, string detail, string stage = "语音识别")
    {
        IOException Failure(string message) { var failure = new IOException(message); failure.Data["Provider.Stage"] = stage; return failure; }
        // Translate known service reasons; never echo raw server messages or credentials.
        if (detail.Contains("AgentPlanDeductNotEnabled", StringComparison.OrdinalIgnoreCase))
            return Failure("火山账号尚未开启 Agent Plan 套餐抵扣。请在套餐控制台开启抵扣设置后重试；无需开启超额后付费。（AgentPlanDeductNotEnabled）");
        if (detail.Contains("QuotaExceeded", StringComparison.OrdinalIgnoreCase) || detail.Contains("quota exceeded", StringComparison.OrdinalIgnoreCase))
            return Failure("Agent Plan 可用额度不足，请在套餐控制台查看用量和恢复时间。");
        return Failure($"Agent Plan {stage}服务返回错误码 {code}。请检查语音权限和配置；可向火山客服提供此错误码。");
    }

    public static byte[] AsrPacket(byte[] payload, int sequence, bool audio, bool last = false)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, true)) gzip.Write(payload);
        // GZipStream emits zero bytes for empty input; the server still requires a complete gzip member.
        var bytes = payload.Length == 0 ? Convert.FromHexString("1F8B080000000000000303000000000000000000") : compressed.ToArray();
        var packet = new byte[12 + bytes.Length];
        packet[0] = 0x11; packet[1] = (byte)((audio ? 0x20 : 0x10) | (last ? 3 : 1)); packet[2] = audio ? (byte)1 : (byte)0x11;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(4), last ? -sequence : sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(8), bytes.Length); bytes.CopyTo(packet, 12); return packet;
    }
    public static (string Text, bool Final) AsrResult(byte[] packet)
    {
        if (packet.Length < 8 || packet[0] >> 4 != 1 || (packet[0] & 15) == 0) throw new InvalidDataException("语音识别响应头无效。");
        int position = (packet[0] & 15) * 4, flags = packet[1] & 15, type = packet[1] >> 4;
        int Read() { if (position + 4 > packet.Length) throw new InvalidDataException("识别响应被截断。"); var value = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(position, 4)); position += 4; return value; }
        if ((flags & 1) != 0) _ = Read();
        if ((flags & 4) != 0) _ = Read();
        int errorCode = type == 15 ? Read() : 0;
        if (type is not (9 or 15)) throw new InvalidDataException("未知识别响应类型。");
        int length = Read();
        if (length < 0 || length != packet.Length - position) throw new InvalidDataException("识别响应长度无效。");
        using var input = new MemoryStream(packet, position, length);
        using var expanded = new MemoryStream();
        if ((packet[2] & 15) == 1)
        {
            using var gzip = new GZipStream(input, CompressionMode.Decompress); var block = new byte[8192]; int count;
            while ((count = gzip.Read(block)) > 0) { if (expanded.Length + count > 1024 * 1024) throw new InvalidDataException("识别响应过大。"); expanded.Write(block, 0, count); }
        }
        else if ((packet[2] & 15) == 0) input.CopyTo(expanded);
        else throw new InvalidDataException("识别响应压缩格式无效。");
        if (type == 15) throw ServiceError(errorCode, Encoding.UTF8.GetString(expanded.ToArray()));
        using var json = JsonDocument.Parse(expanded.ToArray()); var root = json.RootElement;
        if (root.TryGetProperty("code", out var code) && code.TryGetInt32(out var n) && n is not (0 or 1000 or 20000000)) throw ServiceError(n, root.GetRawText());
        var text = root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("text", out var value) ? value.GetString() ?? "" : "";
        if (text.Length > 6000) throw new IOException("识别文字过长。");
        return (text, (flags & 2) != 0);
    }
    public sealed class Recognition : IDisposable
    {
        private readonly ClientWebSocket socket = new();
        private readonly SemaphoreSlim sending = new(1);
        private readonly MemoryStream buffer = new();
        private readonly Action<string> partial;
        private readonly CancellationToken token;
        private Task<string>? receive;
        private int sequence = 1;
        private int disposed;
        public Recognition(Action<string> partial, CancellationToken token) { this.partial = partial; this.token = token; }
        public async Task Connect(AgentOptions options)
        {
            socket.Options.SetRequestHeader("X-Api-Key", Key(options));
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.SetRequestHeader("X-Api-Resource-Id", "volc.seedasr.sauc.duration");
            socket.Options.SetRequestHeader("X-Api-Connect-Id", Guid.NewGuid().ToString());
            try { await socket.ConnectAsync(new Uri(AsrUrl), token); }
            catch (WebSocketException) when ((int)socket.HttpStatusCode >= 400)
            { throw ProviderFailure.Create("识别", (int)socket.HttpStatusCode, ""); }
            await socket.SendAsync(AsrPacket(JsonSerializer.SerializeToUtf8Bytes(new {
                user = new { uid = "rlcd-desktop" }, audio = new { format = "pcm", codec = "raw", rate = 16000, bits = 16, channel = 1 },
                request = new { model_name = "bigmodel", enable_itn = true, enable_punc = true, show_utterances = true, enable_nonstream = false }
            }), sequence++, false), WebSocketMessageType.Binary, true, token);
            _ = await Read(); receive = Receive();
        }
        private async Task<(string Text, bool Final)> Read()
        {
            var message = await SocketPeer.Receive(socket, token) ?? throw new IOException("语音识别连接提前关闭。");
            if (message.Type != WebSocketMessageType.Binary) throw new InvalidDataException("语音识别返回非二进制数据。");
            return AsrResult(message.Data);
        }
        private async Task<string> Receive()
        {
            string text = "";
            while (true) { var result = await Read(); if (result.Text.Length > 0) { text = result.Text; partial(text); } if (result.Final) return text; }
        }
        public async Task Audio(byte[] data)
        {
            await sending.WaitAsync(token);
            try
            {
                // 200 ms chunks as recommended by the streaming ASR service.
                buffer.Write(data);
                if (buffer.Length >= 6400) { await socket.SendAsync(AsrPacket(buffer.ToArray(), sequence++, true), WebSocketMessageType.Binary, true, token); buffer.SetLength(0); }
            }
            finally { sending.Release(); }
        }
        public async Task<string> Finish()
        {
            await sending.WaitAsync(token);
            try { await socket.SendAsync(AsrPacket(buffer.ToArray(), sequence++, true, true), WebSocketMessageType.Binary, true, token); buffer.SetLength(0); }
            finally { sending.Release(); }
            return await (receive ?? throw new IOException("识别尚未连接。")).WaitAsync(TimeSpan.FromSeconds(15), token);
        }
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; socket.Abort(); socket.Dispose(); _ = receive?.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); }
    }
    public static async Task Speak(AgentOptions options, string text, Func<byte[], Task> output, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(90)); ct = timeout.Token;
        using var http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        for (var attempt = 0; ; attempt++)
        {
            long emitted = 0;
            try
            {
                await SpeakOnce(options, text, async pcm => { emitted += pcm.Length; await output(pcm); }, http, ct);
                return;
            }
            catch (IOException ex) when (attempt == 0 && emitted == 0 && ex.Data["Provider.HttpStatus"] is int status && status is 502 or 503 or 504)
            {
                // Retry only a synthesis request that has not played any audio.
                // The model and device commands are not executed again.
                Console.Error.WriteLine($"Agent Plan synthesis retry before audio: HTTP {status}");
                await Task.Delay(500, ct);
            }
        }
    }
    private static async Task SpeakOnce(AgentOptions options, string text, Func<byte[], Task> output, HttpClient http, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TtsUrl);
        request.Headers.Add("X-Api-Key", Key(options)); request.Headers.Add("X-Api-Resource-Id", "seed-tts-2.0");
        request.Content = new StringContent(JsonSerializer.Serialize(new { req_params = new { text, speaker = options.PlanSpeaker, audio_params = new { format = "pcm", sample_rate = 24000 } } }), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw await ProviderFailure.Read("合成", response, Key(options), ct);
        using var stream = await response.Content.ReadAsStreamAsync(ct); using var reader = new StreamReader(stream);
        long bytes = 0; bool finished = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Length > 8 * 1024 * 1024) throw new IOException("语音合成响应过大。");
            using var document = JsonDocument.Parse(line); var item = document.RootElement;
            var code = item.TryGetProperty("code", out var status) ? status.GetInt32() : 0;
            if (code == 20000000) { finished = true; break; }
            if (code != 0) throw ServiceError(code, item.GetRawText(), "语音合成");
            if (!item.TryGetProperty("data", out var encoded) || string.IsNullOrEmpty(encoded.GetString())) continue;
            var pcm = Convert.FromBase64String(encoded.GetString()!);
            if (pcm.Length % 2 != 0 || (bytes += pcm.Length) > 48000 * 90) throw new IOException("合成音频格式或长度异常。");
            if (pcm.AsSpan().StartsWith("RIFF"u8) || pcm.AsSpan().StartsWith("ID3"u8)) throw new IOException("服务未按约定返回原始 PCM 音频。");
            await output(pcm);
        }
        if (bytes == 0) throw new IOException("语音合成没有返回可播放的音频，请重试；若文字出现乱码，请检查操作反馈。");
        if (!finished) throw new IOException("语音合成音频传输中断，请重试。");
    }
    public static async Task<byte[]> Test(AgentOptions options, CancellationToken ct)
    {
        using var pcm = new MemoryStream();
        var speaker = AgentCatalog.Data.Voices.FirstOrDefault(v => v.Id == options.PlanSpeaker);
        var language = speaker?.Language ?? "中文";
        var sample = language switch {
            "日语" => "こんにちは。これは音声のテストです。今日は何をお手伝いしましょうか。",
            "韩语" => "안녕하세요. 음성 미리 듣기입니다. 무엇을 도와드릴까요?",
            "德语" => "Hallo! Dies ist eine Hörprobe. Wie kann ich Ihnen helfen?",
            "法语" => "Bonjour ! Ceci est un aperçu de ma voix. Comment puis-je vous aider ?",
            "俄语" => "Здравствуйте! Это пример моего голоса. Чем я могу вам помочь?",
            "西班牙语" or "墨西哥西语" => "Hola, esta es una prueba de voz. ¿En qué puedo ayudarte?",
            "巴西葡萄牙语" => "Olá! Esta é uma demonstração de voz. Como posso ajudar?",
            "意大利语" => "Ciao! Questa è una prova della voce. Come posso aiutarti?",
            "印尼语" => "Halo! Ini adalah contoh suara. Ada yang bisa saya bantu?",
            "马来语" => "Helo! Ini ialah contoh suara. Apa yang boleh saya bantu?",
            "菲律宾语" => "Kumusta! Ito ay pagsubok ng boses. Paano kita matutulungan?",
            "越南语" => "Xin chào! Đây là bản thử giọng nói. Tôi có thể giúp gì cho bạn?",
            "泰语" => "สวัสดีค่ะ นี่คือตัวอย่างเสียง วันนี้ให้ช่วยอะไรดีคะ",
            "阿拉伯语" or "阿拉伯语（埃及口音）" => "مرحباً، هذه تجربة للصوت. كيف يمكنني مساعدتك اليوم؟",
            _ => speaker?.Group == "外语音色" ? "Hello! This is a voice preview. How can I help you today?" : "你好，这是音色试听。今天有什么可以帮你？"
        };
        await Speak(options, sample, data => { pcm.Write(data); return Task.CompletedTask; }, ct);
        return CompatibleApi.Wave(pcm.ToArray(), 24000);
    }
}
