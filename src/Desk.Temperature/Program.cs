using System.Diagnostics;
using System.Text.Json;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

// A separate local helper reads sensors only. The web application stays unelevated.
if (args.Length != 2 || !int.TryParse(args[1], out var parentId)) return 2;
var directory = Path.GetFullPath(args[0]);
if (!Directory.Exists(directory)) return 2;
using var parent = Process.GetProcessById(parentId);
var parentStarted = parent.StartTime;
void Write(float? cpu, string? sensor, string status)
{
    var path = Path.Combine(directory, "temperature.json");
    var temporary = path + "." + Environment.ProcessId + ".tmp";
    File.WriteAllText(temporary, JsonSerializer.Serialize(new { cpu, sensor, status, parentId, at = DateTimeOffset.UtcNow }));
    File.Move(temporary, path, true);
}
using var identity = WindowsIdentity.GetCurrent();
if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) { Write(null, null, "admin_required"); return 3; }
if (!PawnIo.IsInstalled) { Write(null, null, "driver_missing"); return 4; }
var computer = new Computer { IsCpuEnabled = true };
try
{
    computer.Open();
    while (!parent.HasExited && parent.StartTime == parentStarted)
    {
        var sensors = new List<ISensor>();
        void Read(IHardware hardware) { hardware.Update(); sensors.AddRange(hardware.Sensors.Where(s => s.SensorType == SensorType.Temperature)); foreach (var sub in hardware.SubHardware) Read(sub); }
        foreach (var hardware in computer.Hardware) Read(hardware);
        var sensor = sensors.Where(s => s.Value is > 0 and <= 130)
            .OrderByDescending(s => s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
        Write(sensor?.Value, sensor?.Name, sensor is null ? "no_sensor" : "ready");
        await Task.Delay(3000);
    }
}
catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or System.Management.ManagementException)
{ Write(null, null, "read_failed"); return 5; }
finally { computer.Close(); }
return 0;
