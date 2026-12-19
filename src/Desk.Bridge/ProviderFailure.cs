using System.Text.Json;
using System.Text.RegularExpressions;

namespace Desk.Bridge;

// Provider response text is used for classification only, never returned or logged verbatim.
public static class ProviderFailure
{
    public static async Task<IOException> Read(string stage, HttpResponseMessage response, string? secret, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[65537]; var length = 0;
        while (length < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(length), ct);
            if (count == 0) break;
            length += count;
        }
        var body = length <= 65536 ? System.Text.Encoding.UTF8.GetString(bytes, 0, length) : "";
        string? requestId = null;
        foreach (var name in new[] { "X-Request-Id", "X-Tt-Logid", "X-Api-Connect-Id" })
            if (response.Headers.TryGetValues(name, out var values)) { requestId = values.FirstOrDefault(); break; }
        return Create(stage, (int)response.StatusCode, body, requestId, secret);
    }
    public static IOException Create(string stage, int status, string body, string? requestId = null, string? secret = null)
    {
        var label = stage.Contains("合成", StringComparison.OrdinalIgnoreCase) || stage.Equals("tts", StringComparison.OrdinalIgnoreCase) ? "语音合成"
            : stage.Contains("识别", StringComparison.OrdinalIgnoreCase) || stage.Equals("asr", StringComparison.OrdinalIgnoreCase) ? "语音识别" : "对话";
        string code = "", param = "", message = "", bodyRequestId = "";
        try
        {
            if (body.Length <= 65536)
            {
                using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
                var root = json.RootElement;
                var error = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var nested) && nested.ValueKind == JsonValueKind.Object ? nested : root;
                code = Field(error, "code"); param = Field(error, "param"); message = Field(error, "message");
                bodyRequestId = Field(root, "request_id");
                if (bodyRequestId.Length == 0) bodyRequestId = Field(root, "requestId");
                if (bodyRequestId.Length == 0) bodyRequestId = Field(error, "request_id");
            }
        }
        catch (JsonException) { }
        var detail = code + " " + param + " " + (message.Length > 0 ? message : body[..Math.Min(body.Length, 4096)]);
        var (reason, hint) = Classify(status, detail);
        code = Identifier(code, secret); param = Identifier(param, secret);
        requestId = Identifier(string.IsNullOrWhiteSpace(requestId) ? bodyRequestId : requestId, secret);
        var metadata = new List<string>();
        if (code.Length > 0) metadata.Add("错误码 " + code);
        if (param.Length > 0) metadata.Add("参数 " + param);
        if (requestId.Length > 0) metadata.Add("请求 ID " + requestId);
        var errorMessage = $"{label}服务返回 HTTP {status}：{hint}" + (metadata.Count > 0 ? "（" + string.Join("；", metadata) + "）" : "");
        var result = new IOException(errorMessage);
        result.Data["Provider.Stage"] = label; result.Data["Provider.HttpStatus"] = status;
        result.Data["Provider.Reason"] = reason; result.Data["Provider.Code"] = code;
        result.Data["Provider.Parameter"] = param; result.Data["Provider.RequestId"] = requestId;
        return result;
    }

    private static string Field(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind == JsonValueKind.String ? (value.GetString() ?? "")[..Math.Min(value.GetString()!.Length, 4096)]
            : value.ValueKind == JsonValueKind.Number ? value.GetRawText() : "";
    }

    private static string Identifier(string value, string? secret)
    {
        if (!string.IsNullOrEmpty(secret)) value = value.Replace(secret, "REDACTED", StringComparison.OrdinalIgnoreCase);
        // Reject the whole value instead of turning a URL or header into an apparently safe identifier.
        if (value.Length is 0 or > 160 || !Regex.IsMatch(value, @"\A[A-Za-z0-9_][A-Za-z0-9_.\-\[\]]*\z", RegexOptions.CultureInvariant)) return "";
        if (Regex.IsMatch(value, @"(?:\Ask[-_]|\Abearer|api[-_]?key|access[-_]?token|refresh[-_]?token|\AeyJ)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return "";
        return value;
    }

    private static (string Reason, string Hint) Classify(int status, string detail)
    {
        bool Has(params string[] values) => values.Any(value => detail.Contains(value, StringComparison.OrdinalIgnoreCase));
        if (Has("AgentPlanDeductNotEnabled")) return ("plan_deduction", "账号尚未开启 Agent Plan 套餐抵扣，请在套餐控制台开启抵扣设置。");
        if (Has("quota", "insufficient balance", "insufficient_balance", "额度不足", "余额不足")) return ("quota", "可用额度或余额不足，请查看套餐用量与恢复时间。");
        if (status == 429 || Has("ratelimit", "rate_limit", "rate limit", "too many requests", "请求过于频繁")) return ("rate_limit", "请求频率达到限制，请稍后再试。");
        if (Has("contentfilter", "content_filter", "content policy", "content moderation", "sensitive", "内容审核", "敏感内容", "riskcontrol")) return ("content_filter", "本次输入或回答未通过内容审核，请换一种表达再试。");
        if (Has("text is empty", "text cannot be empty", "empty text", "no valid text", "invalid text", "文本为空", "无有效文本", "没有有效文本")) return ("empty_text", "请求未包含有效文本，请重新说一次；若反复出现，请检查识别结果与合成输入。");
        if (Has("modelnotfound", "model_not_found", "invalidendpointormodel.notfound", "model does not exist", "model not found", "model is offline", "deprecated", "retired", "模型已下线", "模型不存在", "模型已停用")) return ("model_unavailable", "所选模型不存在或已停用，请在网页配置中选择当前可用模型。");
        if (status == 401 || Has("invalidapikey", "invalid_api_key", "invalid api key", "authentication", "invalid token")) return ("authentication", "密钥验证失败，请重新保存当前服务对应的专属 API Key。");
        if (status == 403 || Has("permission", "access denied", "not entitled", "not enabled", "not activated", "not subscribed", "无权限", "未开通", "无权")) return ("permission", "账号未获当前模型或接口的使用权限，请检查该服务的开通状态。");
        if (Has("thinking", "reasoning_effort", "enable_thinking", "思考模式")) return ("thinking", "所选模型不接受当前思考模式参数，请调整该模型的思考模式配置。");
        if (Has("response_format", "json_object", "json_schema", "json mode", "json format", "JSON 格式")) return ("json_format", "所选模型不接受当前 JSON 输出格式设置，请检查该模型的结构化输出支持。");
        if (Has("contextlength", "context_length", "maximum context", "token limit", "too many tokens", "上下文过长")) return ("context_length", "本次对话超过模型上下文长度，请缩短输入或开始新对话。");
        if (status == 400 || Has("invalidparameter", "invalid_parameter", "invalid argument", "参数无效", "参数错误")) return ("parameter", "请求参数不被当前模型或接口接受，请根据下方参数与错误码定位配置。");
        if (status == 404) return ("not_found", "接口或模型未找到，请核对当前服务的接口地址与模型 ID。");
        if (status >= 500) return ("upstream", "服务暂时异常，请稍后再试；可向服务商提供请求 ID 排查。");
        return ("unknown", "服务拒绝或未完成本次请求，请根据错误码与请求 ID 排查。");
    }
}
