using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class ArkModel(AgentConfiguration configuration, AssistantConfiguration? assistant = null, HttpMessageHandler? localHandler = null) : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient localHttp = new(localHandler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    public bool IsLocal => assistant?.Read().ChatMode == "local";
    public bool Configured => IsLocal || configuration.Read().ModelKey.Length > 0;
    public async Task<string> Complete(string instruction, string text, CancellationToken ct, bool json = false, int maxTokens = 1000, IReadOnlyList<ChatMessage>? history = null, AgentOptions? preview = null)
    {
        var local = IsLocal;
        var options = preview ?? configuration.Read();
        var choiceInfo = !local && options.IsPlan ? AgentCatalog.Model(options.ModelId) : null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(local || choiceInfo?.AlwaysThinks == true ? 60 : 25)); ct = timeout.Token;
        if (!local && options.ModelKey.Length == 0) throw new InvalidDataException("请先在豆包配置中保存所选服务的 API Key。");
        using var request = new HttpRequestMessage(HttpMethod.Post, local ? "http://127.0.0.1:1234/v1/chat/completions" : options.IsPlan ? "https://ark.cn-beijing.volces.com/api/plan/v3/chat/completions" : "https://ark.cn-beijing.volces.com/api/v3/chat/completions");
        if (!local) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AgentConfiguration.Unprotect(options.ModelKey));
        var messages = new List<ChatMessage> { new("system", instruction) };
        if (history is not null) messages.AddRange(history);
        messages.Add(new("user", text));
        var body = new Dictionary<string, object> { ["model"] = local ? "xiaodoubao-local" : options.ModelId, ["messages"] = messages,
            ["max_tokens"] = local ? Math.Max(json ? 768 : 1000, maxTokens) : choiceInfo?.AlwaysThinks == true ? Math.Max(4096, maxTokens) : maxTokens, ["stream"] = false };
        if (local) body["reasoning_effort"] = "none";
        else if (choiceInfo?.AlwaysThinks != true) body["thinking"] = new { type = "disabled" };
        if (json && local) body["response_format"] = new { type = "json_schema", json_schema = new { name = "desk_reply", strict = false, schema = new { type = "object" } } };
        else if (json) body["response_format"] = new { type = "json_object" };
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await (local ? localHttp : http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw await ProviderFailure.Read("对话", response, request.Headers.Authorization?.Parameter, ct);
        using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var choice = data.RootElement.GetProperty("choices")[0];
        if (choice.TryGetProperty("finish_reason", out var reason) && reason.GetString() == "length") throw new IOException("豆包文字回答被截断，请重试。");
        return choice.GetProperty("message").GetProperty("content").GetString() ?? "";
    }
    public void Dispose() { http.Dispose(); localHttp.Dispose(); }
}
