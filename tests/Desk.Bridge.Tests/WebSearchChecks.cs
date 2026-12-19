using System.Net;
using System.Text;
using System.Text.Json;
using Desk.Bridge;

internal static class WebSearchChecks
{
    public static async Task Run(Action<bool,string> check, Action<Action,string> reject)
    {
        var at = new DateTimeOffset(2026,10,2,10,0,0,TimeSpan.FromHours(8));
        string Response(params object[] entries) => JsonSerializer.Serialize(new { ResponseMetadata = new { RequestId="fixture" }, Result=new { WebResults=entries } });
        var payload = Response(new { Title="官方文档", Url="https://example.com/docs", Summary="实际资料", PublishTime="2026-10-01" },
            new { Title="无效链接", Url="javascript:alert(1)", Summary="不显示" }, new { Title="不信任凭据链接", Url="https://user:secret@example.com", Summary="不显示" },
            new { Title="另一来源", Url="https://example.com/other", Snippet="摘要后备" });
        var parsed=WebSearch.Parse(" 查资料 ",payload,at);
        check(parsed.Query=="查资料" && parsed.Sources.Length==2 && parsed.Sources[0].Snippet=="实际资料" && parsed.Sources[0].PublishedAt=="2026-10-01", "联网资料只保留有来源和摘要的有效网页");
        check(parsed.Sources[1].Snippet=="摘要后备", "搜索兼容实际摘要与短摘要字段");
        var longResult=WebSearch.Parse("测试",Response(new {Title=new string('标',300), Url="https://example.com", Summary=new string('文',3000)}),at);
        check(longResult.Sources[0].Title.Length==200 && longResult.Sources[0].Snippet.Length==1200,"限制外部网页资料进入模型的长度");
        var many=Enumerable.Range(0,8).Select(i=>(object)new { Title="来源"+i,Url="https://example.com/"+i, Summary="内容" }).ToArray();
        check(WebSearch.Parse("测试",Response(many),at).Sources.Length==5,"单轮最多五个网页来源");
        foreach(var query in new[]{"", " ",new string('x',201),"one\ntwo"}) reject(()=>WebSearch.Query(query),"拒绝无效搜索关键词");
        check(WebSearch.Query(" C# .NET 10 中文 ")=="C# .NET 10 中文","关键词内部大小写和空格保留");
        try { WebSearch.Parse("测试","{\"ResponseMetadata\":{\"Error\":{\"Code\":\"10403\",\"Message\":\"secret-key\"}},\"Result\":null}",at); throw new Exception("Expected provider error"); }
        catch(IOException ex) { check(ex.Message.Contains("抵扣") && !ex.Message.Contains("secret-key"),"HTTP 200 中的搜索权限错误也明确处理且不泄漏原始凭据"); }
        try { WebSearch.Parse("测试",Response(),at); throw new Exception("Expected empty result error"); }
        catch(IOException ex) { check(ex.Message.Contains("没有查到"),"搜索无结果时不编造答案"); }
        check(WebSearch.ServiceError(200,"10406").Contains("额度") && WebSearch.ServiceError(401,"").Contains("密钥"),"搜索额度与鉴权错误可理解");
        var fixture=Path.Combine(Directory.GetCurrentDirectory(),".local","search-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);var config=new AgentConfiguration(fixture);
        config.Save(new(PlanKey:"fixture-search-key"));
        var handler=new SearchHandler(payload);
        using var service=new WebSearch(config,handler);
        var beforeConsent=await service.Find("公开资料",CancellationToken.None);
        check(!service.ProviderEnabled && beforeConsent.Error?.Contains("授权")==true && !handler.CorrectRequest,"首次联网搜索须获得网页授权，未授权不发送密钥");
        service.Enable(true);
        var found=await service.Find("ESP32 官方文档",CancellationToken.None);
        check(found.Error is null && found.Sources.Length==2 && handler.CorrectRequest,"搜索请求固定官方端点、套餐鉴权和公开网页搜索参数");
        service.Remember(found,CancellationToken.None);
        check(service.Latest?.Query==found.Query,"网页可读取最近一次语音查询来源");
        service.Remember(found with {Query="较早查询",FetchedAt=found.FetchedAt.AddSeconds(-1)},CancellationToken.None);
        check(service.Latest?.Query==found.Query,"较早完成采样的慢查询不覆盖新的查询来源");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try { service.Remember(found with {Query="取消的查询"},cancelled.Token); throw new Exception("Expected cancellation"); }
        catch(OperationCanceledException) { check(service.Latest?.Query==found.Query,"取消不能覆盖最近查询"); }
        handler.Status=HttpStatusCode.Forbidden;
        var denied=await service.Find("公开资料",CancellationToken.None);
        check(denied.Error?.Contains("Harness")==true && denied.Sources.Length==0 && denied.Answer.Length==0,"未开启搜索服务时返回设置指引，不给虚假摘要");
        using(var persistent=new WebSearch(config,directory:fixture))persistent.Enable(true);
        using(var persistent=new WebSearch(config,directory:fixture)) { check(persistent.ProviderEnabled,"搜索授权跨重启保留且没有保存明文密钥"); persistent.Enable(false); }
        using(var persistent=new WebSearch(config,directory:fixture))check(!persistent.ProviderEnabled,"关闭联网搜索后停止发送套餐凭据");
    }
    private sealed class SearchHandler(string payload):HttpMessageHandler
    {
        public bool CorrectRequest;
        public HttpStatusCode Status=HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));var root=json.RootElement;
            CorrectRequest=request.Method==HttpMethod.Post && request.RequestUri!.AbsoluteUri==WebSearch.Endpoint &&
                request.Headers.Authorization?.Parameter=="fixture-search-key" && root.GetProperty("Query").GetString()=="ESP32 官方文档" &&
                root.GetProperty("Count").GetInt32()==5 && root.GetProperty("NeedSummary").GetBoolean();
            return new(Status) { Content=new StringContent(payload,Encoding.UTF8,"application/json") };
        }
    }
}
