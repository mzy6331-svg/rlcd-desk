using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Desk.Bridge;

public sealed record TemperatureView(double? Cpu = null, double? Gpu = null, string CpuStatus = "等待温度采集器");

public sealed class TemperatureService(string directory)
{
    private TemperatureView latest = new();
    private readonly object gate = new();
    private Process? collector;
    private string collectorStatus = "CPU 温度未开启，请在网页点击开启";
    public TemperatureView Read() => Volatile.Read(ref latest);
    public string Enable()
    {
        lock (gate)
        {
            if (collector is not null && !collector.HasExited) return "CPU 温度采集已开启";
            var root = Directory.GetParent(Path.GetFullPath(directory))!.FullName;
            var runtime = Path.Combine(root, ".tools", "dotnet", "dotnet.exe");
            var helper = Path.Combine(root, "src", "Desk.Temperature", "bin", "Debug", "net10.0-windows", "Desk.Temperature.dll");
            if (!File.Exists(helper)) throw new IOException("温度采集器尚未编译，请运行项目构建。");
            using var driver = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (driver is null) throw new IOException("需要先安装温度驱动，请双击项目目录的“启用CPU温度.cmd”。");
            var info = new ProcessStartInfo(runtime) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = root };
            info.ArgumentList.Add(helper); info.ArgumentList.Add(Path.GetFullPath(directory)); info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            try {
                collector?.Dispose(); collector = Process.Start(info) ?? throw new IOException("未启动温度采集器。");
                File.WriteAllText(Path.Combine(directory, "temperature-enabled"), "enabled");
                collectorStatus = "正在读取 CPU 温度";
                return "CPU 温度采集已开启，约 5 秒后刷新；下次启动助手会请求 Windows 管理员授权。";
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { collectorStatus = "管理员授权已取消，可在网页重新开启"; throw new IOException(collectorStatus); }
        }
    }
    public static (double? Cpu, string Status) ParseCpu(string json, DateTimeOffset now, int parentId)
    {
        using var data = JsonDocument.Parse(json); var row = data.RootElement;
        if (!row.TryGetProperty("parentId", out var parent) || !parent.TryGetInt32(out var id) || id != parentId ||
            !row.TryGetProperty("at", out var at) || !at.TryGetDateTimeOffset(out var time) || now - time > TimeSpan.FromSeconds(15) || time - now > TimeSpan.FromSeconds(5)) return (null, "CPU 温度数据已过期");
        if (row.TryGetProperty("cpu", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var t) && t is > 0 and <= 130)
            return (t, row.TryGetProperty("sensor", out var sensor) && sensor.ValueKind == JsonValueKind.String ? sensor.GetString() ?? "CPU 温度" : "CPU 温度");
        var status = row.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "";
        return (null, status switch { "admin_required" => "CPU 温度需要管理员授权", "driver_missing" => "CPU 温度驱动尚未安装", "read_failed" => "CPU 温度读取失败，请重新开启", _ => "采集器未读到 CPU 温度" });
    }
    public async Task Run(CancellationToken ct)
    {
        if (File.Exists(Path.Combine(directory, "temperature-enabled")))
            _ = Task.Run(() => {
                try { Enable(); }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { collectorStatus = ex is IOException ? ex.Message : "温度采集器启动失败，可在网页重新开启"; }
            }, ct);
        while (!ct.IsCancellationRequested)
        {
            double? gpu = null, cpu = null; var status = collectorStatus;
            try
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
                if (File.Exists(path))
                {
                    using var process = Process.Start(new ProcessStartInfo(path, "--query-gpu=temperature.gpu --format=csv,noheader,nounits") {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                    if (process is not null)
                    {
                        try
                        {
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(3000);
                            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                            await process.WaitForExitAsync(timeout.Token);
                            var first = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                            if (process.ExitCode == 0 && double.TryParse(first, CultureInfo.InvariantCulture, out var t) && t is >= 0 and <= 130) gpu = t;
                        }
                        finally { if (!process.HasExited) process.Kill(true); }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException) { }
            try
            {
                var path = Path.Combine(directory, "temperature.json");
                if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromSeconds(15))
                {
                    await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(file);
                    (cpu, status) = ParseCpu(await reader.ReadToEndAsync(ct), DateTimeOffset.UtcNow, Environment.ProcessId);
                }
                else if (collector is not null) status = "CPU 温度采集已停止，可在网页重新开启";
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
            Volatile.Write(ref latest, new(cpu, gpu, status));
            await Task.Delay(5000, ct);
        }
    }
}
