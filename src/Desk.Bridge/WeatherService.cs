using System.Text.Json;

namespace Desk.Bridge;

public sealed record WeatherView(string City = "中山市", double? Temperature = null, double? Humidity = null,
    string Condition = "天气获取中", DateTimeOffset? UpdatedAt = null, bool Stale = true, string? Error = null);

public sealed class WeatherService : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string cache;
    private WeatherView latest = new();
    public WeatherService(string directory)
    {
        cache = Path.Combine(directory, "weather.json");
        try { if (File.Exists(cache)) latest = JsonSerializer.Deserialize<WeatherView>(File.ReadAllText(cache), Program.JsonOptions) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException) { }
    }
    public WeatherView Read()
    {
        var value = Volatile.Read(ref latest);
        return value with { Stale = value.UpdatedAt is null || DateTimeOffset.UtcNow - value.UpdatedAt > TimeSpan.FromMinutes(30) || value.Error is not null };
    }
    public async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Zhongshan city centre, WGS84; current outdoor conditions, not the board sensor.
                using var response = await http.GetAsync("https://api.open-meteo.com/v1/forecast?latitude=22.5176&longitude=113.3928&current=temperature_2m,relative_humidity_2m,weather_code&timezone=Asia%2FShanghai", ct);
                response.EnsureSuccessStatusCode();
                using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var current = data.RootElement.GetProperty("current");
                var temperature = current.GetProperty("temperature_2m").GetDouble();
                var humidity = current.GetProperty("relative_humidity_2m").GetDouble();
                if (!double.IsFinite(temperature) || temperature is < -60 or > 65 || humidity is < 0 or > 100) throw new InvalidDataException("天气数据超出范围");
                var observed = DateTimeOffset.Parse(current.GetProperty("time").GetString()! + "+08:00", System.Globalization.CultureInfo.InvariantCulture);
                var value = new WeatherView(Temperature: temperature, Humidity: humidity,
                    Condition: Condition(current.GetProperty("weather_code").GetInt32()), UpdatedAt: observed, Stale: false);
                Volatile.Write(ref latest, value);
                await File.WriteAllTextAsync(cache + ".tmp", JsonSerializer.Serialize(value, Program.JsonOptions), ct);
                File.Move(cache + ".tmp", cache, true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException or OperationCanceledException)
            { Volatile.Write(ref latest, latest with { Error = "天气更新失败", Condition = latest.UpdatedAt is null ? "天气暂不可用" : latest.Condition }); }
            await Task.Delay(latest.Error is null ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(2), ct);
        }
    }
    public static string Condition(int code) => code switch {
        0 => "晴", 1 => "晴间多云", 2 => "多云", 3 => "阴", 45 or 48 => "雾",
        51 or 53 or 55 => "毛毛雨", 56 or 57 or 66 or 67 => "冻雨", 61 => "小雨", 63 => "中雨", 65 => "大雨",
        71 => "小雪", 73 => "中雪", 75 or 77 => "大雪", 80 or 81 or 82 => "阵雨", 85 or 86 => "阵雪",
        95 => "雷雨", 96 or 99 => "雷雨伴冰雹", _ => "天气未知" };
    public void Dispose() => http.Dispose();
}
