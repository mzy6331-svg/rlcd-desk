using Desk.Core;

namespace Desk.Bridge;

public sealed record ChatView(uint Generation, string Phase, string Question, string Answer, string? Error);
public sealed record DeviceView(bool Connected, double? Temperature, double? Humidity, string Transport = "", string Wifi = "", int? Volume = null, bool WakeCapable = false, bool WakeEnabled = false);
public sealed record DeskView(DateTimeOffset Time, MediaView Music, MetricsView Metrics, ChatView Chat,
    DeviceView Device, bool SpeechConfigured, string PluginStatus, WeatherView? Weather = null, string WakeStatus = "按键讲话", ComputerAudioView? ComputerAudio = null);

public sealed class DeskState(Settings settings, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public MediaState Media { get; } = new();
    private readonly object gate = new();
    private MetricsView metrics = new(null, null, 0, 0, "GPU", null);
    private ChatView chat = new(0, "idle", "", "", null);
    private long? chatErrorAt;
    private WeatherView weather = new();
    private string wakeStatus = "按键讲话";
    private ComputerAudioView computerAudio = new();
    public void SetComputerAudio(ComputerAudioView value) { lock (gate) computerAudio = value; }
    public void SetWeather(WeatherView value) { lock (gate) weather = value; }
    public void SetWakeStatus(string value) { lock (gate) wakeStatus = value; }
    private readonly Dictionary<object, (DateTimeOffset Seen, DeviceView View)> devices = new();
    private string pluginStatus = "等待安装或启用网易云连接插件";
    public void SetMetrics(MetricsView value) { lock (gate) metrics = value; }
    public void SetPluginStatus(string value) { lock (gate) pluginStatus = value; }
    public void SetDevice(object source, double? temperature = null, double? humidity = null, string transport = "", string wifi = "", int? volume = null, bool wakeCapable = false, bool wakeEnabled = false)
    {
        lock (gate)
        {
            devices[source] = (DateTimeOffset.UtcNow, new(true, temperature is >= -40 and <= 125 ? temperature : null,
                humidity is >= 0 and <= 100 ? humidity : null, transport is "usb" or "wifi" ? transport : "", wifi, volume, wakeCapable, wakeEnabled));
        }
    }
    public void RemoveDevice(object source) { lock (gate) devices.Remove(source); }
    public void Begin(uint generation, string phase, string question = "")
    {
        lock (gate) { chat = new(generation, phase, question, "", null); chatErrorAt = phase == "error" ? clock.GetTimestamp() : null; }
    }
    public void SetChat(uint generation, string? phase = null, string? question = null, string? answer = null, string? error = null)
    {
        lock (gate)
        {
            if (chat.Generation != generation) return;
            if (phase == "error" && chat.Phase != "error") chatErrorAt = clock.GetTimestamp();
            chat = chat with { Phase = phase ?? chat.Phase, Question = question ?? chat.Question, Answer = answer ?? chat.Answer, Error = error };
            if (chat.Phase != "error") chatErrorAt = null;
        }
    }
    public DeskView Read()
    {
        lock (gate) {
            // Failed voice turns have already released their resources and receive no
            // playback acknowledgment. Expire the notice without waiting for another turn.
            if (chat.Phase == "error" && chatErrorAt is { } at && clock.GetElapsedTime(at) >= TimeSpan.FromSeconds(5)) {
                chat = chat with { Phase = "idle", Error = null }; chatErrorAt = null;
            }
            var media = Media.Read();
            var device = devices.Values.Where(value => DateTimeOffset.UtcNow - value.Seen < TimeSpan.FromSeconds(6))
                .OrderByDescending(value => value.View.Transport == "usb").ThenByDescending(value => value.Seen)
                .Select(value => value.View).FirstOrDefault() ?? new(false, null, null);
            var wake = !settings.Agent.Read().WakeEnabled ? wakeStatus :
                !device.Connected ? "等待开发板" : device.Transport != "usb" ? "唤醒需USB连接" :
                !device.WakeCapable ? "唤醒固件未就绪" : !device.WakeEnabled ? "正在开启唤醒" : "喊“小豆包”";
            return new(ChineseDate.Beijing(clock.GetUtcNow()), media, metrics, chat,
            device,
            settings.SpeechConfigured, !media.Connected && media.TrackId.Length > 0 ? "网易云数据已过期，等待客户端恢复" : pluginStatus, weather, wake, computerAudio);
        }
    }
}
