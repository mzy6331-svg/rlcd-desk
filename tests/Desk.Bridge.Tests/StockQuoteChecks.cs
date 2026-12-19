using Desk.Bridge;

internal static class StockQuoteChecks
{
    public static void Run(Action<bool,string> check, Action<Action,string> reject)
    {
        var fetched = new DateTimeOffset(2026, 10, 2, 11, 30, 0, TimeSpan.FromHours(8));
        var sample = Sample();
        var quote = StockQuotes.Parse("600519", sample, fetched);
        check(quote.Name == "贵州茅台" && quote.Code == "600519" && quote.Price == 1258.62m && quote.Change == 23.04m && quote.ChangePercent == 1.86m,
            "行情解析保留真实股票名称、代码、价格及涨跌");
        check(quote.UpdatedAt == new DateTimeOffset(2026, 9, 30, 16, 14, 58, TimeSpan.FromHours(8)) && quote.FetchedAt == fetched,
            "行情北京时间与本次获取时间分开保存");
        var recent = quote.Summary(fetched);
        check(recent.Contains("最近交易日 2026年9月30日") && recent.Contains("行情可能延迟") && recent.Contains("并非回答这一刻") && !recent.Contains("休市"),
            "非今天的行情标记最近交易日，不猜测停盘原因或声称当前成交价");
        check(quote.Summary(quote.UpdatedAt).Contains("北京时间 16:14:58") && !quote.Summary(quote.UpdatedAt).Contains("最近交易日"),
            "今天的行情仍明示报价更新时间及延迟");
        check(quote.SourceUrl == "https://qt.gtimg.cn/q=sh600519", "行情引用实际查询的腾讯股票报价证据");
        foreach (var (code, symbol) in new[] { ("600519", "sh600519"), ("SH601398", "sh601398"), ("688001", "sh688001"), ("000001", "sz000001"), ("sz300750", "sz300750"), ("301001", "sz301001") })
            check(StockQuotes.NormalizeCode(code) == symbol, "股票代码定位证券市场：" + code);
        foreach (var code in new[] { "sz600519", "sh000001", "sh000300", "900901", "200001", "510300", "00700", "600519&x=1", "https://example.com", "600519,000001" })
            reject(() => StockQuotes.NormalizeCode(code), "拒绝未知市场与查询参数：" + code);
        reject(() => StockQuotes.Parse("000001", sample, fetched), "不把另一证券的行情误当作查询结果");
        reject(() => StockQuotes.Parse("600519", sample.Replace("~600519~", "~600518~"), fetched), "拒绝返回股票代码不一致");
        reject(() => StockQuotes.Parse("600519", sample.Replace("1258.62", "0"), fetched), "拒绝无有效价格的行情");
        reject(() => StockQuotes.Parse("600519", sample.Replace("1258.62", "NaN"), fetched), "拒绝无法解析的价格");
        reject(() => StockQuotes.Parse("600519", sample.Replace("~23.04~", "~100~"), fetched), "拒绝与昨收不一致的涨跌数据");
        reject(() => StockQuotes.Parse("600519", sample.Replace("~1.86~", "~10~"), fetched), "拒绝与昨收不一致的涨幅数据");
        reject(() => StockQuotes.Parse("600519", sample.Replace("20260930161458", "20261330161458"), fetched), "拒绝无效行情日期");
        reject(() => StockQuotes.Parse("600519", sample, quote.UpdatedAt.AddMinutes(-6)), "拒绝超出获取时间的未来行情");
        reject(() => StockQuotes.Parse("600519", "v_pv_none_match=\"1\";", fetched), "未知股票响应不生成假价格");
        foreach (var question in new[] { "查一下今天茅台股份的股价", "贵州茅台现在多少钱一股？", "小豆包，帮我查一下600519股价。", "查询股票sz300750现价是多少", "000001股票" })
            check(StockQuotes.MatchCode(question) is not null, "明确只读股票问价：" + question);
        foreach (var question in new[] { "不要查询茅台股价", "他说‘查一下今天茅台股份的股价’", "打开浏览器搜索茅台股价", "买600519股票", "卖茅台股票", "查茅台和000001股价", "查茅台与五粮液股价", "查询sz600519股价", "查询999999股价", "茅台为什么这么贵", "记录茅台股价", "如果查600519股价会怎样", "茅台价格多少", "贵州茅台酒多少钱" })
            check(StockQuotes.MatchCode(question) is null, "不误截取交易、否定、引用、多股票或网页搜索：" + question);
    }

    private static string Sample()
    {
        var fields = Enumerable.Repeat("", 50).ToArray();
        fields[0] = "1"; fields[1] = "贵州茅台"; fields[2] = "600519";
        fields[3] = "1258.62"; fields[4] = "1235.58"; fields[30] = "20260930161458";
        fields[31] = "23.04"; fields[32] = "1.86"; fields[49] = "CNY";
        return "v_sh600519=\"" + string.Join('~', fields) + "\";";
    }
}
