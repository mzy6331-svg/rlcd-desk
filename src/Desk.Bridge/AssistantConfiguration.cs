using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed record ApiConnection(string BaseUrl = "https://api.openai.com/v1", string ProtectedKey = "");
public sealed record AudioEndpoint(bool UseShared = true, string Model = "", ApiConnection? Connection = null, string Voice = "alloy");
public sealed record AssistantOptions(string ChatMode = "codex", string ChatModel = "", ApiConnection? Shared = null,
    AudioEndpoint? Asr = null, AudioEndpoint? Tts = null);
public sealed record ConnectionInput(string BaseUrl = "", string? ApiKey = null, bool ClearApiKey = false);
public sealed record AudioInput(bool UseShared = true, string Model = "", ConnectionInput? Connection = null, string Voice = "alloy");
public sealed record AssistantInput(string ChatMode = "codex", string ChatModel = "", ConnectionInput? Shared = null,
    AudioInput? Asr = null, AudioInput? Tts = null);

public sealed class AssistantConfiguration
{
    private readonly string path;
    private readonly object gate = new();
    private AssistantOptions current;
    private bool configured;
    public AssistantConfiguration(string directory)
    {
        path = Path.Combine(directory, "assistant.json");
        configured = File.Exists(path);
        current = configured ? JsonSerializer.Deserialize<AssistantOptions>(File.ReadAllText(path), Program.JsonOptions)!
            : new(Shared: new(), Asr: new(Model: "whisper-1", Connection: new()), Tts: new(Model: "tts-1", Connection: new()));
    }
    public bool Configured { get { lock (gate) return configured; } }
    public AssistantOptions Read() { lock (gate) return current; }
    public object View()
    {
        lock (gate)
        {
            static object Connection(ApiConnection? c) => new { baseUrl = c?.BaseUrl ?? "", hasApiKey = !string.IsNullOrEmpty(c?.ProtectedKey) };
            static object Audio(AudioEndpoint? a) => new { useShared = a?.UseShared ?? true, model = a?.Model ?? "", voice = a?.Voice ?? "alloy", connection = Connection(a?.Connection) };
            return new { configured, current.ChatMode, current.ChatModel, shared = Connection(current.Shared), asr = Audio(current.Asr), tts = Audio(current.Tts) };
        }
    }
    public void Save(AssistantInput input)
    {
        lock (gate)
        {
            if (input.ChatMode is not ("codex" or "openai" or "codex-realtime" or "doubao" or "local")) throw new InvalidDataException("请选择回答来源。");
            if (input.ChatMode is "codex-realtime" or "doubao" or "local")
            {
                // This mode does not use API endpoints; preserve their encrypted settings for switching back.
                var realtime = current with { ChatMode = input.ChatMode };
                var staged = path + ".tmp";
                File.WriteAllText(staged, JsonSerializer.Serialize(realtime, new JsonSerializerOptions(Program.JsonOptions) { WriteIndented = true }));
                File.Move(staged, path, overwrite: true);
                current = realtime; configured = true; return;
            }
            var shared = UpdateConnection(input.Shared, current.Shared);
            AudioEndpoint Audio(AudioInput? value, AudioEndpoint? old, string label)
            {
                if (value is null) throw new InvalidDataException($"请填写{label}配置。");
                var model = Model(value.Model, label + "模型");
                var connection = value.UseShared ? old?.Connection ?? new() : UpdateConnection(value.Connection, old?.Connection);
                var voice = Model(value.Voice, "音色");
                return new(value.UseShared, model, connection, voice);
            }
            var updated = new AssistantOptions(input.ChatMode,
                input.ChatMode == "openai" ? Model(input.ChatModel, "聊天模型") : (input.ChatModel ?? "").Trim(), shared,
                Audio(input.Asr, current.Asr, "语音识别"), Audio(input.Tts, current.Tts, "语音合成"));
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(updated, new JsonSerializerOptions(Program.JsonOptions) { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
            current = updated; configured = true;
        }
    }
    private static string Model(string? value, string name)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 200 || value.Any(char.IsControl)) throw new InvalidDataException($"{name}需填写 1–200 个字符。");
        return value;
    }
    public static string NormalizeUrl(string value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || value!.Length > 1000)
            throw new InvalidDataException("Base URL 需为 HTTP/HTTPS 地址，不能包含账号、密钥、查询参数或片段。");
        var host = uri.Host.Trim('[', ']');
        var local = uri.IsLoopback;
        if (IPAddress.TryParse(host, out var ip))
        {
            var b = ip.GetAddressBytes();
            local |= b.Length == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31);
        }
        if (uri.Scheme == "http" && !local) throw new InvalidDataException("外部服务请使用 HTTPS；本机或局域网 IPv4 可以使用 HTTP。");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (new[] { "/chat/completions", "/audio/transcriptions", "/audio/speech" }.Any(path.EndsWith))
            throw new InvalidDataException("Base URL 填写到 /v1 或服务商的兼容前缀，不要包含具体接口路径。");
        return uri.AbsoluteUri.TrimEnd('/');
    }
    private static ApiConnection UpdateConnection(ConnectionInput? input, ApiConnection? previous)
    {
        if (input is null) throw new InvalidDataException("请填写接口地址。");
        var url = NormalizeUrl(input.BaseUrl);
        var key = input.ApiKey?.Trim() ?? "";
        if (key.Length > 4096 || key.Any(char.IsControl)) throw new InvalidDataException("API Key 格式无效。");
        if (!input.ClearApiKey && key.Length == 0 && !string.IsNullOrEmpty(previous?.ProtectedKey) &&
            new Uri(url).GetLeftPart(UriPartial.Authority) != new Uri(previous.BaseUrl).GetLeftPart(UriPartial.Authority))
            throw new InvalidDataException("修改服务地址后，请重新填写密钥或勾选清除密钥，避免把旧密钥发送到其他服务。");
        var protectedKey = input.ClearApiKey ? "" : key.Length == 0 ? previous?.ProtectedKey ?? "" :
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        return new(url, protectedKey);
    }
    public static string Key(ApiConnection connection) => connection.ProtectedKey.Length == 0 ? "" :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(connection.ProtectedKey), null, DataProtectionScope.CurrentUser));
    public static ApiConnection Resolve(AssistantOptions options, AudioEndpoint endpoint) =>
        (endpoint.UseShared ? options.Shared : endpoint.Connection) ?? throw new InvalidDataException("接口连接未配置。");
}
