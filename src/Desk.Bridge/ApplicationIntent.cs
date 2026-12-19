using System.Text;
using System.Text.RegularExpressions;

namespace Desk.Bridge;

public static class ApplicationIntent
{
    // Only a complete, explicit request can open an application. Quoted,
    // negative or instructional questions go through ordinary conversation.
    public static string? Match(string question, string roleName = "小豆包")
    {
        var text = Regex.Replace(question.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[\s，,。.!！?？]", "");
        var name = Regex.Replace(roleName.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[\s，,。.!！?？]", "");
        if (name.Length > 0 && text.StartsWith(name, StringComparison.Ordinal)) text = text[name.Length..];
        var prefix = @"(?:请帮我|麻烦你帮我|麻烦帮我|请|麻烦你|麻烦|帮我|给我|替我|能不能帮我|可以帮我|能帮我)?";
        var target = @"(?<app>微信|wechat|weixin|网易云音乐|网易云|edge浏览器|edge|微软浏览器|chatgpt|chatgpt网页版)";
        var suffix = @"(?:一下|吧|好吗|好么|可以吗|行吗|吗)?";
        var match = Regex.Match(text, "^" + prefix + @"(?:打开|启动|调出)(?:一下)?" + target + suffix + "$", RegexOptions.CultureInvariant);
        if (!match.Success) match = Regex.Match(text, "^" + prefix + "把" + target + @"(?:打开|启动|调出来)" + suffix + "$", RegexOptions.CultureInvariant);
        return match.Groups["app"].Value switch {
            "微信" or "wechat" or "weixin" => "wechat",
            "网易云音乐" or "网易云" => "netease",
            "edge浏览器" or "edge" or "微软浏览器" => "edge",
            "chatgpt" or "chatgpt网页版" => "chatgpt", _ => null
        };
    }
}
