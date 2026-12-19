using System.Security.Cryptography;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class Settings
{
    public int Port { get; set; } = 8765;
    public bool EnableLan { get; set; }
    public string UsbPort { get; set; } = "";
    public string DeviceToken { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public string PluginToken { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public string CodexPath { get; set; } = "codex.exe";
    public string CodexModel { get; set; } = "";
    public string PreferredGpu { get; set; } = "NVIDIA";
    [System.Text.Json.Serialization.JsonIgnore]
    public string DataDirectory { get; private set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public AssistantConfiguration Assistant { get; private set; } = null!;
    [System.Text.Json.Serialization.JsonIgnore]
    public AgentConfiguration Agent { get; private set; } = null!;
    [System.Text.Json.Serialization.JsonIgnore]
    public AgentProfile Profile { get; private set; } = null!;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SpeechConfigured => Assistant.Configured;
    public static Settings Load(string root)
    {
        var data = Path.Combine(root, ".local"); Directory.CreateDirectory(data);
        var path = Path.Combine(data, "settings.json");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var settings = File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), options)! : new Settings();
        settings.DataDirectory = data;
        settings.Assistant = new AssistantConfiguration(data);
        settings.Agent = new AgentConfiguration(data);
        settings.Profile = new AgentProfile(data);
        if (settings.Port is < 1024 or > 65535) throw new InvalidDataException("Port 必须在 1024–65535 之间。");
        if (settings.UsbPort.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(settings.UsbPort, "^COM[0-9]+$"))
            throw new InvalidDataException("UsbPort 必须为空或 COM 串口名称。");
        if (settings.DeviceToken.Length < 32 || settings.PluginToken.Length < 32) throw new InvalidDataException("配对密钥至少 32 个字符。");
        if (!File.Exists(path)) File.WriteAllText(path, JsonSerializer.Serialize(settings, options));
        return settings;
    }
}
