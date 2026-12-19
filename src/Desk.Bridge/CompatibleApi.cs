using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class CompatibleApi : IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(90) };
    private readonly SemaphoreSlim chatGate = new(1);
    private readonly List<object> history = [];
    private AssistantOptions? historyOptions;
    public static byte[] Wave(byte[] pcm, int sampleRate)
    {
        var wav = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(wav); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8)); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1); BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), sampleRate); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2); BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36)); BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), pcm.Length); pcm.CopyTo(wav, 44);
        return wav;
    }
    private static HttpRequestMessage Request(ApiConnection connection, string route, HttpContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, connection.BaseUrl.TrimEnd('/') + route) { Content = content };
        var key = AssistantConfiguration.Key(connection);
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }
    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, string label, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException) { throw new IOException($"{label}无法连接，请检查 Base URL、网络或代理。"); }
        if (response.IsSuccessStatusCode) return response;
        var code = (int)response.StatusCode; response.Dispose();
        // Provider error bodies may echo request headers or credentials. Never relay them.
        throw new IOException($"{label}返回 HTTP {code}。" + (code switch {
            401 or 403 => "请检查密钥和模型权限。", 404 => "请检查接口前缀和模型；服务可能不支持此接口。",
            429 => "请检查额度或稍后重试。", >= 300 and < 400 => "请直接填写最终接口地址，程序不跟随重定向。", _ => "请检查服务状态和模型参数。" }));
    }
    private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var data = new MemoryStream(); var bytes = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(bytes, ct)) > 0) {
            if (data.Length + count > 1024 * 1024) throw new IOException("接口响应过大。");
            data.Write(bytes, 0, count);
        }
        try { return JsonDocument.Parse(data.ToArray()); }
        catch (JsonException) { throw new IOException("服务返回的内容不是有效 JSON，请检查兼容接口地址。"); }
    }
    public async Task<string> Transcribe(AssistantOptions options, byte[] pcm, int rate, CancellationToken ct)
    {
        var asr = options.Asr ?? throw new IOException("尚未配置语音识别接口。");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(asr.Model), "model"); form.Add(new StringContent("json"), "response_format");
        var file = new ByteArrayContent(Wave(pcm, rate)); file.Headers.ContentType = new("audio/wav"); form.Add(file, "file", "recording.wav");
        using var request = Request(AssistantConfiguration.Resolve(options, asr), "/audio/transcriptions", form);
        using var response = await Send(request, "语音识别接口", ct); using var doc = await ReadJson(response, ct);
        if (!doc.RootElement.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) throw new IOException("识别接口没有返回 text 字段。");
        var result = text.GetString() ?? "";
        if (result.Length > 8000) throw new IOException("识别结果过长。");
        return result.Trim();
    }
    public async Task Speak(AssistantOptions options, string text, Func<byte[], Task> audio, CancellationToken ct)
    {
        var tts = options.Tts ?? throw new IOException("尚未配置语音合成接口。");
        using var request = Request(AssistantConfiguration.Resolve(options, tts), "/audio/speech",
            Json(new { model = tts.Model, input = text, voice = tts.Voice, response_format = "pcm" }));
        using var response = await Send(request, "语音合成接口", ct);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (new[] { "json", "text", "wav", "mpeg", "mp3", "ogg", "flac", "aac", "mp4" }.Any(x => contentType.Contains(x, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("语音接口未返回原始 PCM，请确认支持 24 kHz、16 位、单声道 PCM 输出。");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[4097]; var carry = 0; long total = 0;
        var count = await stream.ReadAtLeastAsync(buffer.AsMemory(0, 12), 12, throwOnEndOfStream: false, cancellationToken: ct);
        if (buffer.AsSpan(0, count).StartsWith("RIFF"u8) || buffer.AsSpan(0, count).StartsWith("ID3"u8) ||
            buffer.AsSpan(0, count).StartsWith("OggS"u8) || buffer.AsSpan(0, count).StartsWith("fLaC"u8))
            throw new IOException("语音接口忽略了 PCM 格式要求，返回了封装音频。");
        while (count > 0)
        {
            count += carry; total += count - carry;
            if (total > 24000 * 2 * 180) throw new IOException("单段语音超过播放长度上限。");
            var even = count & ~1;
            if (even > 0) await audio(buffer.AsSpan(0, even).ToArray());
            carry = count - even; if (carry > 0) buffer[0] = buffer[even];
            count = await stream.ReadAsync(buffer.AsMemory(carry, 4096), ct);
        }
        if (carry != 0 || total == 0) throw new IOException("语音接口返回空音频或不完整 PCM。");
    }
    public async Task Ask(AssistantOptions options, string text, Action<string> delta, CancellationToken ct, bool test = false)
    {
        await chatGate.WaitAsync(ct);
        try
        {
            if (!ReferenceEquals(options, historyOptions)) { history.Clear(); historyOptions = options; }
            var messages = new List<object> { new { role = "system", content = "你是中文桌面语音助手。用适合朗读的简洁自然语言回答，避免 Markdown。只回答问题，不执行电脑操作。" } };
            if (!test) messages.AddRange(history);
            messages.Add(new { role = "user", content = text });
            using var request = Request(options.Shared ?? new(), "/chat/completions", Json(new { model = options.ChatModel, messages, stream = true }));
            using var response = await Send(request, "聊天接口", ct);
            var answer = new StringBuilder();
            void Append(string value) { var part = value[..Math.Min(value.Length, Math.Max(0, 6000 - answer.Length))]; answer.Append(part); if (part.Length > 0) delta(part); }
            if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
                var eventData = new StringBuilder(); var complete = false;
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    if (line.Length > 1024 * 1024 || eventData.Length + line.Length > 1024 * 1024) throw new IOException("聊天流事件过大。");
                    if (line.StartsWith("data:")) eventData.AppendLine(line[5..].TrimStart());
                    if (line.Length != 0 || eventData.Length == 0) continue;
                    var data = eventData.ToString().Trim(); eventData.Clear();
                    if (data == "[DONE]") { complete = true; break; }
                    using var doc = JsonDocument.Parse(data);
                    if (doc.RootElement.TryGetProperty("error", out _)) throw new IOException("聊天服务报告流式错误，请检查模型和服务状态。");
                    if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                        choices[0].TryGetProperty("delta", out var d) && d.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String) Append(content.GetString()!);
                    if (doc.RootElement.TryGetProperty("choices", out var finished) && finished.GetArrayLength() > 0 &&
                        finished[0].TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String) complete = true;
                    if (answer.Length >= 6000) { complete = true; break; }
                }
                if (!complete) throw new IOException("聊天流提前中断，请重试。");
            }
            else
            {
                using var doc = await ReadJson(response, ct);
                if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                    choices[0].TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String) Append(content.GetString()!);
            }
            if (answer.Length == 0) throw new IOException("聊天接口没有返回文字回答，请检查模型和 Chat Completions 兼容性。");
            if (!test) {
                history.Add(new { role = "user", content = text }); history.Add(new { role = "assistant", content = answer.ToString() });
                while (history.Count > 12) history.RemoveRange(0, 2);
            }
        }
        catch (JsonException) { throw new IOException("聊天流返回了无效 JSON。"); }
        finally { chatGate.Release(); }
    }
    public void Dispose() { http.Dispose(); chatGate.Dispose(); }
}
