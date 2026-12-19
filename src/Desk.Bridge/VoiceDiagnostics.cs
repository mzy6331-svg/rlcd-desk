using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Desk.Bridge;

public sealed record VoiceFailureView(DateTimeOffset Time, string Stage, string Model, string Speaker, string Message);

public static class VoiceDiagnostics
{
    private const long FileLimit = 128 * 1024;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> LocalMessages = new(StringComparer.Ordinal) {
        "没有听清，请靠近开发板再说一次。", "豆包没有返回回答。", "豆包没有返回回答，请再说一次。",
        "豆包文字回答被截断，请重试。", "录音超过 30 秒或格式无效。", "识别文字过长。",
        "语音识别连接提前关闭。", "识别尚未连接。", "语音合成响应过大。", "合成音频格式或长度异常。",
        "服务未按约定返回原始 PCM 音频。", "语音合成没有返回可播放的音频，请重试；若文字出现乱码，请检查操作反馈。",
        "语音合成音频传输中断，请重试。", "语音合成未完整返回音频，请重试。", "语音服务返回了不完整 PCM 数据。",
        "本地语音识别未启动，请使用桌面助手快捷方式重新启动。", "本机中文朗读失败，请检查 Windows 中文语音包。"
    };

    public static string Describe(string stage, Exception error)
    {
        var label = Stage(stage);
        if (error is IOException && error.Data["Provider.Stage"] is string providerStage && providerStage is "对话" or "语音合成" or "语音识别") return error.Message;
        if (error is JsonException) return $"{label}返回的输出格式有误，请重试；若持续出现，请检查模型的 JSON 输出设置。";
        if (error is InvalidDataException)
            return error.Message switch {
                "模型返回未知音乐指令。" => "对话模型返回了未知音乐指令，已跳过执行，请换一种表达。",
                "模型返回未知指令，已跳过执行。" => "对话模型返回了未知指令，已跳过执行，请换一种表达。",
                "请先在豆包配置中保存所选服务的 API Key。" or "请先保存 Agent Plan 专属 API Key。" => error.Message,
                _ => $"{label}返回的指令或数据格式无效，已跳过处理，请重试。"
            };
        if (error is OperationCanceledException or TimeoutException) return $"{label}请求超时，请重试。";
        if (error is WebSocketException) return $"{label}连接中断，请检查网络后重试。";
        if (error is HttpRequestException or SocketException) return $"{label}网络请求失败，请检查网络后重试。";
        if (error is IOException && LocalMessages.Contains(error.Message)) return error.Message;
        if (error is FormatException) return $"{label}返回的数据编码格式有误，请重试。";
        return $"{label}处理失败，请重试；若持续出现，请查看最近错误记录。";
    }

    public static void Record(string directory, string stage, AgentOptions options, Exception error)
    {
        try
        {
            var item = new VoiceFailureView(DateTimeOffset.UtcNow, Stage(stage), Identifier(options.ModelId), Identifier(options.IsPlan ? options.PlanSpeaker : options.Speaker), Describe(stage, error));
            var line = JsonSerializer.Serialize(item, Json) + Environment.NewLine;
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "voice-errors.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(line) > FileLimit) File.Move(path, path + ".previous", true);
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch (Exception) { /* Diagnostics must not interrupt voice recovery. */ }
    }

    public static VoiceFailureView[] Read(string directory)
    {
        lock (Gate)
        {
            var result = new List<VoiceFailureView>();
            var path = Path.Combine(directory, "voice-errors.jsonl");
            foreach (var file in new[] { path + ".previous", path })
            {
                try
                {
                    if (!File.Exists(file)) continue;
                    foreach (var line in File.ReadLines(file))
                    {
                        try
                        {
                            if (JsonSerializer.Deserialize<VoiceFailureView>(line, Json) is { } item && item.Time != default
                                && !string.IsNullOrWhiteSpace(item.Stage) && !string.IsNullOrWhiteSpace(item.Model)
                                && !string.IsNullOrWhiteSpace(item.Speaker) && !string.IsNullOrWhiteSpace(item.Message)) result.Add(item);
                        }
                        catch (JsonException) { }
                    }
                }
                catch (Exception) { }
            }
            return result.TakeLast(20).Reverse().ToArray();
        }
    }

    private static string Stage(string stage) => stage.Contains("识别", StringComparison.OrdinalIgnoreCase) || stage.Equals("asr", StringComparison.OrdinalIgnoreCase) ? "语音识别"
        : stage.Contains("合成", StringComparison.OrdinalIgnoreCase) || stage.Equals("tts", StringComparison.OrdinalIgnoreCase) ? "语音合成"
        : stage.Contains("播放", StringComparison.OrdinalIgnoreCase) ? "音频播放" : "对话";

    private static string Identifier(string value) => value.Length is > 0 and <= 160 && Regex.IsMatch(value, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant)
        && !Regex.IsMatch(value, @"(?:\Ask[-_]|\Abearer|api[-_]?key|access[-_]?token|refresh[-_]?token|\AeyJ)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? value : "未记录";
}
