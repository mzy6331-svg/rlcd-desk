using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Desk.Core;

namespace Desk.Bridge;

public sealed record StockQuoteView(string Name, string Code, decimal Price, decimal Change,
    decimal ChangePercent, DateTimeOffset UpdatedAt, DateTimeOffset FetchedAt)
{
    public string SourceUrl => "https://qt.gtimg.cn/q=" + StockQuotes.NormalizeCode(Code);
    public string Summary(DateTimeOffset now)
    {
        var at = ChineseDate.Beijing(UpdatedAt);
        var date = at.Date == ChineseDate.Beijing(now).Date
            ? $"报价更新时间为北京时间 {at:HH:mm:ss}"
            : $"这是最近交易日 {at:yyyy年M月d日 HH:mm:ss} 的报价";
        var change = Change > 0 ? "上涨" : Change < 0 ? "下跌" : "持平";
        var movement = Change == 0 ? "较昨收持平" : FormattableString.Invariant($"较昨收{change} {Math.Abs(Change):0.00} 元，{Math.Abs(ChangePercent):0.00}%");
        return FormattableString.Invariant($"{Name}（{Code}）报价 {Price:0.00} 元，{movement}。{date}，行情可能延迟，并非回答这一刻的成交价。来源：腾讯财经。");
    }
}

public sealed class StockQuotes : IDisposable
{
    private const int MaxBytes = 32 * 1024;
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly Encoding Gbk = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public async Task<StockQuoteView> Get(string code, CancellationToken ct)
    {
        var symbol = NormalizeCode(code);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await http.GetAsync("https://qt.gtimg.cn/q=" + symbol, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("股票行情响应过长");
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var result = new MemoryStream();
            var buffer = new byte[4096];
            int count;
            while ((count = await source.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (result.Length + count > MaxBytes) throw new InvalidDataException("股票行情响应过长");
                result.Write(buffer, 0, count);
            }
            var text = Gbk.GetString(result.ToArray());
            return Parse(symbol, text, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new HttpRequestException("股票行情查询超时，请稍后重试。"); }
        catch (DecoderFallbackException ex)
        { throw new InvalidDataException("股票行情编码无法识别", ex); }
    }

    public static string NormalizeCode(string code)
    {
        var value = code.Trim().ToLowerInvariant();
        var match = Regex.Match(value, @"^(?<market>sh|sz)?(?<code>[0-9]{6})$", RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException("请输入支持的六位 A 股代码");
        var digits = match.Groups["code"].Value;
        var market = digits[..3] switch
        {
            "600" or "601" or "603" or "605" or "688" => "sh",
            "000" or "001" or "002" or "003" or "300" or "301" => "sz",
            _ => throw new InvalidDataException("暂不支持该股票代码或证券市场")
        };
        if (match.Groups["market"].Success && match.Groups["market"].Value != market)
            throw new InvalidDataException("股票代码与证券市场不匹配");
        return market + digits;
    }

    public static StockQuoteView Parse(string code, string text, DateTimeOffset fetchedAt)
    {
        var symbol = NormalizeCode(code);
        var envelope = Regex.Match(text.Trim(), "^v_" + symbol + "=\"(?<data>[^\"\\r\\n]*)\";$", RegexOptions.CultureInvariant);
        if (!envelope.Success) throw new InvalidDataException("没有获得该股票的有效行情");
        var fields = envelope.Groups["data"].Value.Split('~');
        if (fields.Length < 33 || fields[2] != symbol[2..] || string.IsNullOrWhiteSpace(fields[1]) ||
            fields[1].Length > 64 || fields[1].Any(char.IsControl)) throw new InvalidDataException("股票行情标识无效");
        if (!decimal.TryParse(fields[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) || price is <= 0 or > 1_000_000 ||
            !decimal.TryParse(fields[4], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var previous) || previous is <= 0 or > 1_000_000 ||
            !decimal.TryParse(fields[31], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var change) ||
            !decimal.TryParse(fields[32], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) ||
            change is < -1_000_000 or > 1_000_000 || percent is < -1_000_000 or > 1_000_000 ||
            Math.Abs(price - previous - change) > 0.02m ||
            Math.Abs(change / previous * 100 - percent) > 0.02m)
            throw new InvalidDataException("股票价格或涨跌数据无效");
        if (!DateTime.TryParseExact(fields[30], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
            throw new InvalidDataException("股票行情更新时间无效");
        var updatedAt = new DateTimeOffset(timestamp, TimeSpan.FromHours(8));
        if (updatedAt > fetchedAt.AddMinutes(5) || updatedAt.Year < 2000) throw new InvalidDataException("股票行情时间异常");
        return new(fields[1], fields[2], price, change, percent, updatedAt, fetchedAt);
    }

    public static string? MatchCode(string question)
    {
        var normalized = Regex.Replace(question.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[\s，,。.!！?？]", "");
        if (!Regex.IsMatch(normalized, "股价|现价|股票|一股")) return null;
        if (Regex.IsMatch(normalized, "[\"'“”‘’「」『』`]|不要|不用|别|不查|无需|取消|如果|假如|如何|怎么|怎样|他说|她说|举例|例如|记住|提醒|买|卖|交易|下单|打开|浏览器|网页|网站|百度|bing|谷歌|搜索|搜一下|搜一搜|和|以及|分别|对比|比较|、|跟|与")) return null;
        const string target = @"(?<target>贵州茅台|茅台股份|茅台|(?:sh|sz)?[0-9]{6})";
        var match = Regex.Match(normalized,
            "^(?:小豆包)?(?:请|麻烦你|麻烦)?(?:帮我|给我)?(?:查询|查一下|查查|查|看看|看一下)?" +
            "(?:今天|现在|当前|最新)?(?:股票)?" + target +
            "(?:今天|现在|当前|最新)?的?(?:股票价格|股价|现价|股票|价格|多少钱一股|一股多少钱)" +
            "(?:是多少|多少|多少钱|怎么样)?(?:呀|啊|呢|吧|吗|好吗)?$", RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var value = match.Groups["target"].Value;
        if (value.Contains("茅台", StringComparison.Ordinal)) return "600519";
        try { return NormalizeCode(value)[2..]; }
        catch (InvalidDataException) { return null; }
    }

    public void Dispose() => http.Dispose();
}
