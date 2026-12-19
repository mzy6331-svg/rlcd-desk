using System.Net;
using System.Text;
using System.Text.Json;
using Desk.Bridge;

internal static class LocalModelChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), ".local", "local-model-check-" + Guid.NewGuid().ToString("N"));
        var settings = Settings.Load(directory);
        var before = new AssistantOptions("openai", "previous-model", new("http://127.0.0.1:8317/v1", "previous-shared-key"),
            new(false, "previous-asr", new("http://127.0.0.1:8318/v1", "previous-asr-key")),
            new(false, "previous-tts", new("http://127.0.0.1:8319/v1", "previous-tts-key"), "previous-voice"));
        File.WriteAllText(Path.Combine(settings.DataDirectory, "assistant.json"), JsonSerializer.Serialize(before, Desk.Bridge.Program.JsonOptions));
        // Deliberately invalid ciphertext proves local operation does not decrypt old cloud credentials.
        File.WriteAllText(Path.Combine(settings.DataDirectory, "agent.json"), """{"provider":"realtime","protectedApiKey":"invalid-cloud-ciphertext","protectedPlanKey":"invalid-plan-ciphertext"}""");
        settings = Settings.Load(directory);
        settings.Assistant.Save(new(ChatMode: "local"));
        check(settings.Assistant.Read() with { ChatMode = before.ChatMode } == before, "本地模式只切换回答来源，保留原加密连接和音频配置");
        var restored = new AssistantConfiguration(settings.DataDirectory);
        check(restored.Read().ChatMode == "local", "本地模式设置跨重启保留");

        var handler = new LocalHandler();
        using var model = new ArkModel(settings.Agent, settings.Assistant, handler);
        check(model.IsLocal && model.Configured, "本地模型无需有效云密钥即可使用");
        var history = new[] { new ChatMessage("user", "上一句"), new ChatMessage("assistant", "上次回答") };
        var answer = await model.Complete("只输出 JSON。", "当前问题", CancellationToken.None, json: true, maxTokens: 500, history: history);
        using var reply = JsonDocument.Parse(answer);
        check(reply.RootElement.GetProperty("action").GetString() == "chat" && handler.Calls == 1 && handler.SafeRequest,
            "本地聊天固定回环地址和模型别名，不解密或发送原云密钥");
        using var request = JsonDocument.Parse(handler.Body!);
        var root = request.RootElement;
        var messages = root.GetProperty("messages");
        check(messages.GetArrayLength() == 4 && messages[0].GetProperty("content").GetString() == "只输出 JSON。" &&
            messages[1].GetProperty("content").GetString() == "上一句" && messages[3].GetProperty("content").GetString() == "当前问题",
            "本地请求保留角色提示、本轮问题及连续会话顺序");
        check(root.GetProperty("response_format").GetProperty("type").GetString() == "json_schema" &&
            root.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema").GetProperty("type").GetString() == "object" &&
            !root.TryGetProperty("thinking", out _) && !root.TryGetProperty("chat_template_kwargs", out _) && root.GetProperty("reasoning_effort").GetString() == "none" &&
            root.GetProperty("max_tokens").GetInt32() >= 768, "本地意图输出使用兼容的对象格式及独立推理参数和预算");

        settings.Profile.Save(new("小豆包", true, "你叫小豆包，回答简短。", false));
        using var memory = new AgentMemory(settings.DataDirectory);
        await using var router = new AgentRouter(settings, new DeskState(settings), memory, model, new DeviceCommands(), new WindowsAudio());
        var routed = await router.Route("你好", null, 1, CancellationToken.None);
        check(routed.Text == "本地回答" && routed.Conversation, "本地普通聊天通过原智能体路由，非Plan配置也返回角色回答");

        handler.Status = HttpStatusCode.ServiceUnavailable;
        try { await model.Complete("测试", "测试", CancellationToken.None); throw new Exception("Expected local server failure."); }
        catch (IOException error) { check(error.Message.Contains("HTTP 503") && handler.SafeRequest, "本地服务出错时明确失败，不转发到云模型"); }
    }

    private sealed class LocalHandler : HttpMessageHandler
    {
        public string? Body;
        public int Calls;
        public bool SafeRequest;
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Calls++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(Body);
            SafeRequest = request.Method == HttpMethod.Post && request.RequestUri!.AbsoluteUri == "http://127.0.0.1:1234/v1/chat/completions" &&
                request.Headers.Authorization is null && json.RootElement.GetProperty("model").GetString() == "xiaodoubao-local" &&
                !Body.Contains("invalid-cloud-ciphertext") && !Body.Contains("invalid-plan-ciphertext") && !Body.Contains("previous-shared-key");
            var body = JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = "{\"action\":\"chat\",\"answer\":\"本地回答\"}" } } } });
            return new(Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
