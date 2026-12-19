using System.Text.RegularExpressions;

namespace Desk.Bridge;

public static class BrowserSearchIntent
{
    // Browser control requires a complete request; the captured keyword stays literal.
    public static string? Match(string question, string roleName = "小豆包")
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 500 || question.Any(char.IsControl) ||
            question.IndexOfAny(['"', '\'', '“', '”', '‘', '’', '「', '」', '『', '』', ';', '；']) >= 0) return null;
        var text = question.Trim();
        if (!string.IsNullOrWhiteSpace(roleName) && text.StartsWith(roleName.Trim(), StringComparison.OrdinalIgnoreCase))
            text = text[roleName.Trim().Length..].TrimStart(' ', '，', ',', '：', ':');
        var prefix = @"(?:请帮我|麻烦你帮我|麻烦帮我|请|麻烦你|麻烦|帮我|给我|替我|能不能帮我|可以帮我|能帮我)?\s*";
        var browser = @"(?:Edge\s*(?:浏览器)?|微软浏览器|浏览器)";
        var command = @"(?:(?:打开|启动)(?:一下)?\s*" + browser + @"\s*(?:来\s*)?|(?:用|在)\s*" + browser + @"\s*)";
        var match = Regex.Match(text, "^" + prefix + command + @"(?>搜索|搜|查)(?>一下|)\s*(?<query>.+?)\s*[。！？.!?]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success) return null;
        var query = match.Groups["query"].Value.Trim();
        if (Regex.IsMatch(query, @"^[。！？.!?]+$|(?:然后|接着|并且|同时|(?:再|并|和|与|随后|之后|接下来)\s*(?:帮我|给我|替我)?\s*(?:打开|启动|搜索|搜|查|播放|切换|调节|调整|关闭|发送|执行))",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) return null;
        try { WindowsApplications.SearchUrl(query); }
        catch (InvalidDataException) { return null; }
        return query;
    }
}
