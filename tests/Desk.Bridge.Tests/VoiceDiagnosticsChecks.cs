using System.Net.WebSockets;
using System.Text.Json;
using Desk.Bridge;

internal static class VoiceDiagnosticsChecks
{
    public static void Run(Action<bool, string> check)
    {
        const string secret = "sk-do-not-log-this-token";
        check(VoiceDiagnostics.Describe("合成", ProviderFailure.Create("合成", 400, """{"code":"InvalidParameter","param":"text","message":"text is empty"}""")).Contains("HTTP 400"), "已脱敏的服务错误保留详细诊断");
        check(VoiceDiagnostics.Describe("对话", new JsonException(secret)).Contains("对话返回的输出格式有误"), "模型 JSON 格式问题不会被误报为网络故障");
        var unknown = VoiceDiagnostics.Describe("对话", new InvalidDataException("模型返回未知指令，已跳过执行。"));
        check(unknown.Contains("未知指令") && !unknown.Contains("网络"), "未知指令提示明确且不误导用户检查网络");
        check(VoiceDiagnostics.Describe("识别", new TimeoutException(secret)).Contains("语音识别请求超时"), "识别超时保留实际阶段");
        check(VoiceDiagnostics.Describe("合成", new WebSocketException(secret)).Contains("语音合成连接中断"), "连接中断与请求超时分开提示");
        check(VoiceDiagnostics.Describe("对话", new HttpRequestException(secret)).Contains("网络请求失败"), "HTTP 传输故障与服务业务错误分开提示");
        check(VoiceDiagnostics.Describe("识别", new IOException("没有听清，请靠近开发板再说一次。")) == "没有听清，请靠近开发板再说一次。", "本地固定识别提示保持可读");
        foreach (var error in new Exception[] { new IOException(secret), new InvalidDataException(secret), new JsonException(secret), new Exception(secret), new FormatException(secret) })
            check(!VoiceDiagnostics.Describe(secret, error).Contains(secret), "未知异常与阶段不回显密钥：" + error.GetType().Name);
        var directory = Path.Combine(Directory.GetCurrentDirectory(), ".local", "voice-diagnostics-" + Guid.NewGuid().ToString("N"));
        var options = new AgentOptions();
        VoiceDiagnostics.Record(directory, "识别", options, new IOException(secret));
        var records = VoiceDiagnostics.Read(directory);
        check(records.Length == 1 && records[0].Stage == "语音识别" && records[0].Model == options.ModelId && records[0].Speaker == options.PlanSpeaker, "诊断文件重新读取时保留阶段模型音色");
        var path = Path.Combine(directory, "voice-errors.jsonl");
        check(!File.ReadAllText(path).Contains(secret) && !File.ReadAllText(path).Contains("stack"), "本地诊断不保存异常原文或堆栈");
        File.AppendAllText(path, "invalid JSON\n{}\n");
        check(VoiceDiagnostics.Read(directory).Length == 1, "损坏 JSON 与缺少诊断字段的日志行均跳过");
        for (int i = 0; i < 23; i++) VoiceDiagnostics.Record(directory, "对话", options, new TimeoutException());
        check(VoiceDiagnostics.Read(directory).Length == 20, "坏行跳过且最多返回最近 20 条错误");
        File.WriteAllText(path, new string('x', 128 * 1024));
        VoiceDiagnostics.Record(directory, "合成", options, new IOException("语音合成音频传输中断，请重试。"));
        check(File.Exists(path + ".previous") && new FileInfo(path).Length < 128 * 1024 && VoiceDiagnostics.Read(directory).Length == 1, "日志超出 128KB 后只保留一份轮换文件");
        VoiceDiagnostics.Record(directory, "对话", options with { PlanModel = "https://user:" + secret + "@example.com", PlanSpeaker = secret }, new Exception(secret));
        check(!File.ReadAllText(path).Contains(secret) && VoiceDiagnostics.Read(directory)[0].Model == "未记录", "诊断元数据不记录 URL 用户信息或密钥形态字段");
        VoiceDiagnostics.Record(path, "对话", options, new IOException(secret));
        check(VoiceDiagnostics.Read(path).Length == 0, "诊断路径不可用时不会影响服务");
    }
}
