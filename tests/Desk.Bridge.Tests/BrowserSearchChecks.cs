using Desk.Bridge;

internal static class BrowserSearchChecks
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var url = WindowsApplications.SearchUrl("  C# ESP32 & 今天的股价?  ");
        check(url == "https://www.bing.com/search?q=" + Uri.EscapeDataString("C# ESP32 & 今天的股价?"), "浏览器搜索保留关键词并编码为固定 HTTPS 地址");
        check(WindowsApplications.SearchUrl("https://evil.example/path?x=1&y=2").StartsWith("https://www.bing.com/search?q=https%3A%2F%2F", StringComparison.Ordinal) &&
            !WindowsApplications.SearchUrl("--user-data-dir=example & calc.exe").Contains(" & ", StringComparison.Ordinal), "网址和命令形式的关键词只会被编码成搜索文本");
        reject(() => WindowsApplications.SearchUrl(""), "搜索拒绝空关键词");
        reject(() => WindowsApplications.SearchUrl(null!), "搜索拒绝缺失关键词");
        reject(() => WindowsApplications.SearchUrl("   "), "搜索拒绝纯空白关键词");
        reject(() => WindowsApplications.SearchUrl(new string('a', 201)), "搜索拒绝超过 200 字符的关键词");
        reject(() => WindowsApplications.SearchUrl("a\r\nb"), "搜索拒绝换行控制字符");
        reject(() => WindowsApplications.SearchUrl("a\0b"), "搜索拒绝空字符");
        check(WindowsApplications.SearchUrl(new string('a', 200)).EndsWith(new string('a', 200), StringComparison.Ordinal), "搜索允许 200 字符边界");
        check(BrowserSearchIntent.Match("打开浏览器搜索今日贵州茅台股价") == "今日贵州茅台股价" &&
            BrowserSearchIntent.Match("用Edge浏览器搜索某词") == "某词" &&
            BrowserSearchIntent.Match("帮我打开浏览器搜一下 ESP32-S3 RLCD") == "ESP32-S3 RLCD" &&
            BrowserSearchIntent.Match("小豆包，请用 Edge 浏览器搜索 C# programming！") == "C# programming" &&
            BrowserSearchIntent.Match("豆豆，帮我在微软浏览器查一下中山天气。", "豆豆") == "中山天气", "真实语音短语识别固定浏览器搜索并保留大小写和内部空格");
        check(new[] {
            "不要打开浏览器搜索茅台", "别帮我打开浏览器搜索茅台", "如何打开浏览器搜索茅台", "怎么用Edge浏览器搜索茅台",
            "他说打开浏览器搜索茅台", "“打开浏览器搜索茅台”是什么意思", "打开浏览器搜索‘某词’", "打开浏览器搜索茅台，然后打开微信",
            "打开浏览器搜索茅台并打开微信", "打开浏览器搜索茅台和打开微信", "打开浏览器搜索茅台；打开微信", "帮我打开浏览器搜索茅台再帮我播放音乐",
            "打开浏览器搜索", "打开浏览器搜索。", "查一下茅台股价", "打开 Chrome 搜索茅台", "打开浏览器搜索 a\nb", "打开浏览器搜索" + new string('a', 201)
        }.All(x => BrowserSearchIntent.Match(x) is null), "否定、引用、指导、多步骤、缺失和非法关键词不会启动浏览器");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var didCancel = false;
        try { new WindowsApplications().Search("中山天气", cancelled.Token); }
        catch (OperationCanceledException) { didCancel = true; }
        check(didCancel, "取消搜索请求不会实际打开浏览器");
    }
}
