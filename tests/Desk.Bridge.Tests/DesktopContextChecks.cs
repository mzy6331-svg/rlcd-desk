using System.Text.Json;
using Desk.Bridge;
using Desk.Core;

internal static class DesktopContextChecks
{
    public static void Run(Action<bool,string> check)
    {
        var clock = new DesktopClock(new(2026,10,1,15,59,58,TimeSpan.Zero));
        var fixture = Path.Combine(Directory.GetCurrentDirectory(),".local","desktop-context-"+Guid.NewGuid().ToString("N"));
        var state = new DeskState(Settings.Load(fixture),clock);
        state.SetWeather(new("中山市",30,71,"阴",clock.GetUtcNow(),false));
        state.Media.SetTrack("known","玩味","陈慧娴",256520);
        state.Media.SetPlayback("known",206000,true);
        var view=state.Read();
        check(DesktopContext.DateSummary(view).Contains("2026年10月1日") && DesktopContext.DateSummary(view).Contains("23:59:58") && DesktopContext.DateSummary(view).Contains("国庆节"),"语音日期和秒钟来自本轮系统时间与北京时间");
        clock.Advance(3);
        check(DesktopContext.DateSummary(state.Read()).Contains("2026年10月2日") && DesktopContext.DateSummary(state.Read()).Contains("00:00:01"),"每轮重新读取时钟，跨午夜不沿用旧日期");
        check(DesktopContext.MusicSummary(view.Music).Contains("《玩味》") && DesktopContext.MusicSummary(view.Music).Contains("陈慧娴") && DesktopContext.MusicSummary(view.Music).Contains("正在播放") && DesktopContext.MusicSummary(view.Music).Contains("3:26"),"歌曲事实包含真实曲名歌手与进度");
        state.Media.SetPlayback("known",206000,false);
        check(DesktopContext.MusicSummary(state.Read().Music).Contains("已暂停"),"暂停的歌曲不会被描述为正在播放");
        state.Media.Disconnect();
        check(DesktopContext.MusicSummary(state.Read().Music).Contains("未连接") && !DesktopContext.MusicSummary(state.Read().Music).Contains("玩味"),"断线后的旧曲目不被当作当前歌曲");
        check(DesktopContext.WeatherSummary(view.Weather).Contains("中山市") && DesktopContext.WeatherSummary(view.Weather).Contains("30摄氏度") && DesktopContext.WeatherSummary(view.Weather).Contains("71%"),"室外天气使用已查询城市的温湿度");
        check(DesktopContext.WeatherSummary(view.Weather! with { Stale=true }).Contains("缓存") && DesktopContext.WeatherSummary(view.Weather! with { Stale=true }).Contains("更新时间"),"缓存天气明确标记非实时并附数据时间");
        var missing=DesktopContext.WeatherSummary(new("测试市",double.NaN,null,"未知"));
        check(missing.Contains("气温暂未获取") && missing.Contains("湿度暂未获取") && !missing.Contains("NaN") && !missing.Contains("0%"),"天气缺失值和异常值不会变成零或空数值");
        using var json=JsonDocument.Parse(DesktopContext.Input("现在几点，正在放什么歌？",view));
        check(json.RootElement.GetProperty("userMessage").GetString()=="现在几点，正在放什么歌？" && json.RootElement.GetProperty("currentDesktopFacts").GetProperty("music").GetString()!.Contains("玩味"),"本轮问题与只读桌面事实分开传入模型");
        check(DesktopContext.View(view).Time.Offset==TimeSpan.FromHours(8) && DesktopContext.View(view).TimeZone=="Asia/Shanghai","网页与语音采用一致北京时间");
        foreach(var pair in new[]{("小豆包，帮我打开微信。","wechat"),("请把网易云音乐打开一下","netease"),("能帮我打开 Edge 浏览器吗？","edge"),("打开 ChatGPT 网页版","chatgpt"),("启动网易云","netease")})
            check(ApplicationIntent.Match(pair.Item1)==pair.Item2,"明确单应用打开请求："+pair.Item1);
        foreach(var question in new[]{"不要打开微信","如何打开微信？","他说‘打开微信’","如果打开微信会怎样","打开微信然后发消息","打开 powershell","打开 https://example.com","打开 F:\\Weixin\\Weixin.exe","关闭微信","我想知道打开微信的方法"})
            check(ApplicationIntent.Match(question) is null,"不误执行："+question);
    }
    private sealed class DesktopClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>now;
        public void Advance(int seconds)=>now=now.AddSeconds(seconds);
    }
}
