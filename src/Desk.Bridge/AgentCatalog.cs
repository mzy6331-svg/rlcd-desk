using System.Text.Json;

namespace Desk.Bridge;

public sealed record AgentModelChoice(string Id, string Name, string Group, string Description, bool AlwaysThinks = false);
public sealed record AgentVoiceChoice(string Id, string Name, string Group, string Language, string Gender);
public sealed record AgentCatalogData(string UpdatedAt, string ModelSource, string VoiceSource, AgentModelChoice[] Models, AgentVoiceChoice[] Voices);

public static class AgentCatalog
{
    public static AgentCatalogData Data { get; } = Load();
    private static AgentCatalogData Load()
    {
        using var stream = typeof(AgentCatalog).Assembly.GetManifestResourceStream("Desk.Bridge.agent-catalog.json")!;
        return JsonSerializer.Deserialize<AgentCatalogData>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }
    public static AgentModelChoice? Model(string? id) => Data.Models.FirstOrDefault(m => m.Id == id);
    public static void ValidateModel(string? id)
    {
        if (Model(id) is null) throw new InvalidDataException("请选择列表中的 Small 套餐对话模型。");
    }
    public static void ValidateVoice(string? id, string current)
    {
        // Keep an existing custom voice usable, but new selections must match the TTS 2.0 catalog.
        if (string.IsNullOrWhiteSpace(id) || id != current && !Data.Voices.Any(v => v.Id == id))
            throw new InvalidDataException("请选择列表中的语音 2.0 音色。");
    }
    public static AgentOptions Preview(AgentOptions saved, string? model = null, string? speaker = null)
    {
        if (!saved.IsPlan) throw new InvalidDataException("试听与试用选项仅适用于 Agent Plan。");
        if (model is not null) ValidateModel(model);
        if (speaker is not null) ValidateVoice(speaker, saved.PlanSpeaker);
        return saved with { PlanModel = model ?? saved.PlanModel, PlanSpeaker = speaker ?? saved.PlanSpeaker };
    }
}
