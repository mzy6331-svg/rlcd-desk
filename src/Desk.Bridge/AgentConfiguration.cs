using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed record AgentOptions(string AppId = "", string ProtectedToken = "", string ProtectedApiKey = "",
    string TextModel = "doubao-seed-2-0-mini-260428", string VoiceModel = "O", string Speaker = "",
    bool WakeEnabled = false, bool AutomaticMemory = true, string Provider = "agent-plan",
    string ProtectedPlanKey = "", string PlanModel = "doubao-seed-2.0-mini", string PlanSpeaker = "zh_female_vv_uranus_bigtts", bool ContinuousEnabled = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPlan => Provider == "agent-plan";
    [System.Text.Json.Serialization.JsonIgnore]
    public string ModelKey => IsPlan ? ProtectedPlanKey : ProtectedApiKey;
    [System.Text.Json.Serialization.JsonIgnore]
    public string ModelId => IsPlan ? PlanModel : TextModel;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Configured => IsPlan ? ProtectedPlanKey.Length > 0 : AppId.Length > 0 && ProtectedToken.Length > 0 && ProtectedApiKey.Length > 0;
}
public sealed record AgentInput(string AppId = "", string? Token = null, string? ApiKey = null,
    string TextModel = "doubao-seed-2-0-mini-260428", string VoiceModel = "O", string Speaker = "",
    bool WakeEnabled = false, bool AutomaticMemory = true, bool ClearToken = false, bool ClearApiKey = false,
    string Provider = "agent-plan", string? PlanKey = null, bool ClearPlanKey = false,
    string PlanModel = "doubao-seed-2.0-mini", string PlanSpeaker = "zh_female_vv_uranus_bigtts", bool ContinuousEnabled = false);

public sealed class AgentConfiguration
{
    private readonly string path;
    private AgentOptions current;
    private readonly object gate = new();
    public AgentConfiguration(string directory)
    {
        path = Path.Combine(directory, "agent.json");
        current = File.Exists(path) ? JsonSerializer.Deserialize<AgentOptions>(File.ReadAllText(path), Program.JsonOptions) ?? new() : new();
    }
    public AgentOptions Read() { lock (gate) return current; }
    public object View() { var c = Read(); return new { c.AppId, hasToken = c.ProtectedToken.Length > 0, hasApiKey = c.ProtectedApiKey.Length > 0,
        c.TextModel, c.VoiceModel, c.Speaker, c.WakeEnabled, c.ContinuousEnabled, c.AutomaticMemory, c.Provider, c.PlanModel, c.PlanSpeaker,
        hasPlanKey = c.ProtectedPlanKey.Length > 0, voiceConfigured = c.Configured,
        planBaseUrl = "https://ark.cn-beijing.volces.com/api/plan/v3", asrModel = "doubao-seed-asr-2.0", ttsModel = "doubao-seed-tts-2.0" }; }
    public void Save(AgentInput input)
    {
        static string Field(string? value, int max, bool required = false)
        {
            value = (value ?? "").Trim();
            if (value.Length > max || value.Any(char.IsControl) || required && value.Length == 0) throw new InvalidDataException("请检查字段长度与必填项。");
            return value;
        }
        lock (gate)
        {
            if (input.Provider is not ("agent-plan" or "realtime")) throw new InvalidDataException("请选择 Agent Plan 或独立实时语音服务。");
            if (input.Provider == "agent-plan") {
                AgentCatalog.ValidateModel(input.PlanModel);
                AgentCatalog.ValidateVoice(input.PlanSpeaker, current.PlanSpeaker);
            }
            var appId = Field(input.AppId, 100);
            if (appId != current.AppId && input.Token is null or "" && !input.ClearToken && current.ProtectedToken.Length > 0)
                throw new InvalidDataException("修改 App ID 时请重新填写 Access Token，或勾选清除。");
            string Secret(string? value, string old, bool clear) => clear ? "" : string.IsNullOrWhiteSpace(value) ? old : Protect(Field(value, 4096));
            var next = new AgentOptions(appId, Secret(input.Token, current.ProtectedToken, input.ClearToken), Secret(input.ApiKey, current.ProtectedApiKey, input.ClearApiKey),
                Field(input.TextModel, 200, true), Field(input.VoiceModel, 100, true), Field(input.Speaker, 200), input.WakeEnabled, input.AutomaticMemory,
                input.Provider, Secret(input.PlanKey, current.ProtectedPlanKey, input.ClearPlanKey), Field(input.PlanModel, 200, true), Field(input.PlanSpeaker, 200, true), input.ContinuousEnabled);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions(Program.JsonOptions) { WriteIndented = true }));
            File.Move(path + ".tmp", path, true); current = next;
        }
    }
    private static string Protect(string value) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    public static string Unprotect(string value) => value.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
}
