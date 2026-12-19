using Desk.Bridge;

internal static class WindowsApplicationsChecks
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        check(new[] { "wechat", "netease", "edge", "chatgpt" }.All(WindowsApplications.IsAllowed), "常用应用仅接受固定白名单 ID");
        check(new string?[] { null, "", "WeChat", "cmd", "powershell", "calculator", "https://example.com", @"F:\Weixin\Weixin.exe", "edge --flag" }
            .All(x => !WindowsApplications.IsAllowed(x)), "模型不能通过路径、命令或网址扩展启动权限");
        reject(() => new WindowsApplications().Open("cmd", CancellationToken.None), "启动前拒绝非白名单应用");
        check(WindowsApplications.IsExecutablePath("wechat", @"F:\Weixin\Weixin.exe") &&
            WindowsApplications.IsExecutablePath("netease", @"F:\网易云音乐\cloudmusic.exe") &&
            WindowsApplications.IsExecutablePath("edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"), "识别本机已安装的微信、网易云和 Edge 执行文件");
        check(!WindowsApplications.IsExecutablePath("edge", @"\\server\share\msedge.exe") &&
            !WindowsApplications.IsExecutablePath("wechat", @"F:\Weixin\Uninstall.exe") &&
            !WindowsApplications.IsExecutablePath("edge", "msedge.exe") &&
            !WindowsApplications.IsExecutablePath("edge", @"C:\Apps\msedge.exe --flag") &&
            !WindowsApplications.IsExecutablePath("edge", "\"C:\\Apps\\msedge.exe\"") &&
            !WindowsApplications.IsExecutablePath("chatgpt", @"C:\Apps\Codex.exe"), "应用发现拒绝远程路径、卸载程序和带参数命令");
        const string full = "OpenAI.ChatGPT-Desktop_1.2026.100.0_x64__2p2nqsd0c76g0";
        const string manifest = "<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10'><Identity Name='OpenAI.ChatGPT-Desktop'/><Applications><Application Id='App'/></Applications></Package>";
        check(WindowsApplications.ChatGptAppId(full, manifest) == "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0!App", "ChatGPT 桌面应用使用真实包身份生成固定启动标识");
        check(WindowsApplications.ChatGptAppId("OpenAI.Codex_26.928.4866.0_x64__2p2nqsd0c76g0", manifest) is null &&
            WindowsApplications.ChatGptAppId(full, manifest.Replace("OpenAI.ChatGPT-Desktop", "OpenAI.Codex")) is null &&
            WindowsApplications.ChatGptAppId(full.Replace("2p2nqsd0c76g0", "thirdparty"), manifest) is null,
            "不会把显示名称 ChatGPT 的 Codex 或其他发布者误当 ChatGPT 桌面版");
        check(WindowsApplications.ChatGptAppId(full, "<invalid>") is null &&
            WindowsApplications.ChatGptAppId(full, manifest.Replace("Id='App'", "Id='App --unsafe'")) is null &&
            WindowsApplications.ChatGptAppId(full, "<!DOCTYPE Package [<!ENTITY x SYSTEM 'file:///C:/test'>]><Package>&x;</Package>") is null,
            "桌面应用标识拒绝无效 XML、外部实体和参数注入");
        check(WindowsApplications.ChatGptWebUrl == "https://chatgpt.com/", "ChatGPT 网页回退固定到官方入口");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var didCancel = false;
        try { new WindowsApplications().Open("edge", cancelled.Token); }
        catch (OperationCanceledException) { didCancel = true; }
        check(didCancel, "取消请求不会实际启动应用");
    }
}
