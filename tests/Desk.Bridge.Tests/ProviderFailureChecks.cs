using System.Text.Json;
using Desk.Bridge;

internal static class ProviderFailureChecks
{
    public static void Run(Action<bool, string> check)
    {
        var thinking = ProviderFailure.Create("对话", 400, """{"error":{"code":"InvalidParameter","param":"thinking.type","message":"thinking is not supported"},"request_id":"request-123"}""");
        check(thinking.Message.Contains("对话服务返回 HTTP 400") && thinking.Message.Contains("思考模式") && thinking.Message.Contains("thinking.type") && thinking.Message.Contains("request-123"), "服务错误保留阶段、HTTP 与已过滤的结构化定位信息");
        check((string?)thinking.Data["Provider.Reason"] == "thinking" && (string?)thinking.Data["Provider.Code"] == "InvalidParameter", "安全错误诊断不需要保留原始响应");
        check(ProviderFailure.Create("合成", 400, """{"error":{"code":"BadRequest","message":"text is empty"}}""").Message.Contains("语音合成服务返回 HTTP 400：请求未包含有效文本"), "空文本合成失败可直接定位输入问题");
        check(ProviderFailure.Create("识别", 200, """{"code":45000003,"message":"no valid text","request_id":"r-2"}""").Message.Contains("45000003") && ProviderFailure.Create("识别", 200, """{"code":45000003,"message":"no valid text"}""").Message.Contains("语音识别"), "HTTP 200 业务错误仍保留业务码与识别阶段");
        foreach (var pair in new[] {
            ("response_format json_object is unsupported", "JSON 输出格式"),
            ("ModelNotFound", "模型不存在或已停用"),
            ("model has been deprecated", "模型不存在或已停用"),
            ("PermissionDenied", "使用权限"),
            ("QuotaExceeded", "额度或余额不足"),
            ("RateLimitExceeded", "请求频率"),
            ("ContentFilter", "内容审核"),
            ("AgentPlanDeductNotEnabled", "套餐抵扣"),
            ("context_length exceeded", "上下文长度"),
            ("InvalidParameter", "请求参数") })
            check(ProviderFailure.Create("对话", 400, JsonSerializer.Serialize(new { code = pair.Item1, message = pair.Item1 })).Message.Contains(pair.Item2), "已知服务失败分类：" + pair.Item2);
        foreach (var item in new[] { (401, "密钥验证失败"), (403, "使用权限"), (429, "请求频率"), (404, "接口或模型未找到"), (503, "服务暂时异常") })
            check(ProviderFailure.Create("对话", item.Item1, "").Message.Contains(item.Item2), "空响应仍根据 HTTP 定位：" + item.Item1);
        var malformed = ProviderFailure.Create("合成", 400, "<html>private details should never be displayed</html>");
        check(!malformed.Message.Contains("private") && malformed.Message.Contains("HTTP 400"), "非 JSON 响应不回显原文");
        check(ProviderFailure.Create("对话", 200, "{}").Data["Provider.Reason"] as string == "unknown", "缺失错误字段可安全生成诊断");
        const string secret = "sk-sensitiveTOKEN-123456";
        var protectedFields = ProviderFailure.Create("对话", 400, JsonSerializer.Serialize(new {
            error = new { code = "Invalid." + secret, param = "field." + secret, message = "Private message " + secret }, request_id = "r." + secret
        }), secret: secret);
        check(Safe(protectedFields, secret) && protectedFields.Message.Contains("REDACTED") && !protectedFields.Message.Contains("Private message"), "code、param、请求 ID 和响应 message 中的实际密钥均不泄露");
        var headerSecret = ProviderFailure.Create("识别", 400, "{}", "request-" + secret, secret);
        check(Safe(headerSecret, secret) && headerSecret.Message.Contains("REDACTED"), "响应头请求 ID 中的实际密钥同样脱敏");
        foreach (var value in new[] { "https://user:private-token@example.com", "Bearer private-token", "sk-unprovidedSecret", "eyJhbGciOiJub25l.InNlY3JldCI.signature", "ApiKey_private", "error\nAuthorization", "<script>secret</script>", "中文秘密" })
        {
            var failure = ProviderFailure.Create("合成", 400, JsonSerializer.Serialize(new { error = new { code = value, param = value, message = "response text that must remain private" }, request_id = value }));
            check(!failure.Message.Contains(value) && !failure.Message.Contains("private-token") && (string?)failure.Data["Provider.Code"] == "" && (string?)failure.Data["Provider.Parameter"] == "" && (string?)failure.Data["Provider.RequestId"] == "", "元数据拒绝 URL、凭据形态或非白名单字符：" + value.Split('\n')[0]);
        }
        var header = ProviderFailure.Create("对话", 400, """{"request_id":"body-request"}""", "header-request");
        check(header.Message.Contains("header-request") && !header.Message.Contains("body-request"), "优先采用响应头中的安全请求 ID");
    }

    private static bool Safe(IOException failure, string secret) => !failure.Message.Contains(secret, StringComparison.OrdinalIgnoreCase)
        && failure.Data.Values.Cast<object>().All(value => !value.ToString()!.Contains(secret, StringComparison.OrdinalIgnoreCase));
}
