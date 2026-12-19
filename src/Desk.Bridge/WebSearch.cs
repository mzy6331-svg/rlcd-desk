using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Desk.Core;

namespace Desk.Bridge;

public sealed record SearchSource(string Title, string Url, string Snippet, string PublishedAt = "");
public sealed record SearchView(string Query, string Answer, DateTimeOffset FetchedAt, SearchSource[] Sources, string? Error = null);

public sealed class WebSearch : IDisposable
{
    public const string Endpoint = "https://open.feedcoopapi.com/search_api/web_search";
    private readonly AgentConfiguration configuration;
    private readonly HttpClient http;
    private readonly StockQuotes quotes = new();
    private readonly string? approvalPath;
    private int providerEnabled;
    private SearchView? latest;
    public WebSearch(AgentConfiguration configuration, HttpMessageHandler? handler = null, string? directory = null)
    {
        this.configuration = configuration;
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        approvalPath = directory is null ? null : Path.Combine(directory,"search-provider-enabled");
        providerEnabled = approvalPath is not null && File.Exists(approvalPath) ? 1 : 0;
    }
    public bool ProviderEnabled => Volatile.Read(ref providerEnabled) != 0;
    public void Enable(bool enabled)
    {
        if (approvalPath is not null) { if (enabled) File.WriteAllText(approvalPath, Endpoint); else File.Delete(approvalPath); }
        Volatile.Write(ref providerEnabled, enabled ? 1 : 0);
    }
    public SearchView? Latest => Volatile.Read(ref latest);
    public void Remember(SearchView value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        SearchView? previous;
        do { previous = Latest; if (previous is not null && previous.FetchedAt > value.FetchedAt) return; }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref latest, value, previous), previous));
    }
    public static string Query(string? value)
    {
        if (value is null || value.Any(char.IsControl)) throw new InvalidDataException("搜索关键词不能含控制字符。");
        value = value.Trim();
        if (value.Length is < 1 or > 200) throw new InvalidDataException("请输入 1–200 个字符的搜索关键词。");
        return value;
    }
    public async Task<SearchView> Find(string query, CancellationToken ct, bool allowCloud = true)
    {
        query = Query(query);
        ct.ThrowIfCancellationRequested();
        try
        {
            if (StockQuotes.MatchCode(query) is { } code)
            {
                var quote = await quotes.Get(code, ct);
                return new(query, quote.Summary(DateTimeOffset.Now), quote.FetchedAt,
                    [new("腾讯行情 · " + quote.Name + " " + quote.Code, quote.SourceUrl,
                        $"行情更新时间：{ChineseDate.Beijing(quote.UpdatedAt):yyyy年M月d日 HH:mm:ss}；数据可能延迟。")]);
            }
            if (!allowCloud) throw new IOException("本地模式不使用豆包搜索套餐。可以说“用 Edge 搜索关键词”；公开股票行情仍可直接查询。");
            if (!ProviderEnabled) throw new IOException("普通联网搜索尚未启用，请先在网页“搜索与查询”授权复用套餐密钥。浏览器搜索和公开股票行情可直接使用。");
            var options = configuration.Read();
            if (!options.IsPlan || options.ProtectedPlanKey.Length == 0)
                throw new IOException("联网搜索需要已配置的 Agent Plan 套餐密钥；也可以使用“用 Edge 搜索”。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AgentConfiguration.Unprotect(options.ProtectedPlanKey));
            request.Content = new StringContent(JsonSerializer.Serialize(new {
                Query = query, SearchType = "web", Count = 5, NeedSummary = true, Filter = new { NeedUrl = true, NeedContent = false }
            }), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) throw new IOException(ServiceError((int)response.StatusCode, ""));
            if (response.Content.Headers.ContentLength is > 2097152) throw new IOException("搜索结果过大，请缩短或细化关键词。");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, timeout.Token)) != 0)
            {
                if (bytes.Length + count > 2097152) throw new IOException("搜索结果过大，请缩短或细化关键词。");
                bytes.Write(buffer, 0, count);
            }
            return Parse(query, Encoding.UTF8.GetString(bytes.ToArray()), DateTimeOffset.Now);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return Failure(query, "联网查询超时，请稍后重试或使用“用 Edge 搜索”。"); }
        catch (HttpRequestException)
        { return Failure(query, "联网查询连接失败，请检查网络后重试。"); }
        catch (Exception ex) when (ex is IOException or JsonException or System.Security.Cryptography.CryptographicException)
        { return Failure(query, ex is IOException ? ex.Message : "搜索返回格式异常或密钥无法读取，请检查设置后重试。"); }
    }
    private static SearchView Failure(string query, string error) => new(query, "", DateTimeOffset.Now, [], error);
    public static string ServiceError(int status, string code) => status switch {
        401 => "豆包搜索鉴权失败，请检查 Agent Plan 套餐密钥。",
        403 => "豆包搜索未获授权或套餐抵扣未开启，请到火山 Agent Plan 的 Harness 开启豆包搜索抵扣后重试。",
        429 => "豆包搜索额度不足或请求过于频繁，请检查套餐额度，稍后重试。",
        _ => code is "10403" or "10408" ? "豆包搜索尚未开通，请到火山 Agent Plan 的 Harness 开启豆包搜索抵扣后重试。" :
            code.Contains("Quota", StringComparison.OrdinalIgnoreCase) || code is "10406" or "10407" or "700429" ? "豆包搜索额度不足或请求过于频繁，请检查套餐及搜索额度。" :
            $"豆包搜索暂时不可用（HTTP {status}），请检查搜索服务状态后重试。"
    };
    public static SearchView Parse(string query, string json, DateTimeOffset fetchedAt)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new IOException("豆包搜索返回格式异常。");
        if (root.TryGetProperty("ResponseMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
            meta.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var code = error.TryGetProperty("Code", out var value) ? value.ToString() :
                error.TryGetProperty("CodeN", out value) ? value.ToString() : "";
            // Never echo raw provider error messages, which may contain credentials.
            throw new IOException(ServiceError(200, code));
        }
        if (!root.TryGetProperty("Result", out var result) || result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("WebResults", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new IOException("豆包搜索没有返回网页资料，请换一个更具体的关键词。");
        var sources = new List<SearchSource>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string Field(string name, int max) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Clean(value.GetString()!, max) : "";
            var url = Field("Url", 2048);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0) continue;
            var title = Field("Title", 200);
            var snippet = Field("Summary", 1200);
            if (snippet.Length == 0) snippet = Field("Snippet", 1200);
            if (snippet.Length == 0) snippet = Field("Content", 1200);
            if (title.Length == 0 || snippet.Length == 0) continue;
            sources.Add(new(title, url, snippet, Field("PublishTime", 80)));
            if (sources.Count == 5) break;
        }
        if (sources.Count == 0) throw new IOException("没有查到可引用的网页资料，请换一个更具体的关键词。");
        return new(Query(query), "", fetchedAt, sources.ToArray());
    }
    private static string Clean(string value, int max) => new string(value.Where(c => !char.IsControl(c) || c is '\n' or '\t').Take(max).ToArray()).Trim();
    public void Dispose() { http.Dispose(); quotes.Dispose(); }
}
