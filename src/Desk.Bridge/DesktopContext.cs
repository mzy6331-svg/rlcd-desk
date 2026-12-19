using System.Globalization;
using System.Text.Json;
using Desk.Core;

namespace Desk.Bridge;

public sealed record DesktopContextView(DateTimeOffset Time, string DateLabel, string TimeZone,
    WeatherView? Weather, MediaView Music, MetricsView Metrics);

public static class DesktopContext
{
    public static DesktopContextView View(DeskView state) => new(ChineseDate.Beijing(state.Time),
        ChineseDate.Label(state.Time), "Asia/Shanghai", state.Weather, state.Music, state.Metrics);
    public static string DateSummary(DeskView state) => $"今天是{ChineseDate.Label(state.Time)}，北京时间 {ChineseDate.Beijing(state.Time):HH:mm:ss}。";
    public static string WeatherSummary(WeatherView? weather)
    {
        if (weather is null) return "暂时没有获取到当地天气。";
        var temperature = Reading(weather.Temperature, "摄氏度");
        var humidity = Reading(weather.Humidity, "%");
        var observed = weather.UpdatedAt is { } at ? $"数据更新时间 {ChineseDate.Beijing(at):M月d日 HH:mm}。" : "";
        return $"{weather.City}：{weather.Condition}，气温{temperature}，湿度{humidity}。" +
            (weather.Stale ? "这是缓存或尚未更新的天气，不能当作当前实时天气。" + observed : "");
    }
    public static string MusicSummary(MediaView music)
    {
        if (!music.Connected) return "网易云当前未连接，无法确认正在播放的歌曲。";
        if (music.TrackId.Length == 0) return "网易云已连接，当前没有获取到歌曲。";
        return $"网易云当前歌曲《{music.Title}》，歌手{music.Artist}，{(music.Playing ? "正在播放" : "已暂停")}。" +
            $"播放进度 {music.PositionMs / 60000}:{music.PositionMs / 1000 % 60:00}，" +
            (music.DurationMs > 0 ? $"总时长 {music.DurationMs / 60000}:{music.DurationMs / 1000 % 60:00}。" : "总时长暂未获取。");
    }
    private static string Reading(double? value, string unit) => value is { } n && double.IsFinite(n)
        ? n.ToString("0", CultureInfo.InvariantCulture) + unit : "暂未获取";
    public static string Input(string question, DeskView state) => JsonSerializer.Serialize(new {
        userMessage = question,
        currentComputerMetrics = AgentRouter.MetricsSummary(state.Metrics),
        currentDesktopFacts = new {
            dateTime = DateSummary(state), weather = WeatherSummary(state.Weather), music = MusicSummary(state.Music)
        }
    }, new JsonSerializerOptions(Program.JsonOptions) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
