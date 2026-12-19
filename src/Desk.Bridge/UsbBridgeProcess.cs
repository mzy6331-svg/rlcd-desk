using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed class UsbBridgeProcess : IAsyncDisposable
{
    private readonly Process? child;
    private readonly Task? output;

    public UsbBridgeProcess(Settings settings)
    {
        if (string.IsNullOrEmpty(settings.UsbPort)) return;
        var root = Directory.GetParent(settings.DataDirectory)!.FullName;
        var python = Path.Combine(root, ".tools", "espressif", "python_env", "idf5.5_py3.12_env", "Scripts", "python.exe");
        var script = Path.Combine(root, "scripts", "Usb-Bridge.py");
        if (!File.Exists(python) || !File.Exists(script)) throw new IOException("USB 连接工具缺失，请运行固件环境安装脚本。");
        var info = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        info.Environment["PYTHONUTF8"] = "1";
        info.ArgumentList.Add(script); info.ArgumentList.Add("--parent"); info.ArgumentList.Add(Environment.ProcessId.ToString());
        child = Process.Start(info) ?? throw new IOException("无法启动 USB 连接工具。");
        child.StandardInput.WriteLine(JsonSerializer.Serialize(new { port = settings.UsbPort, bridgePort = settings.Port, token = settings.DeviceToken }));
        child.StandardInput.Close();
        output = Task.WhenAll(CopyLog(child.StandardOutput, Path.Combine(settings.DataDirectory, "usb.log")),
            CopyLog(child.StandardError, Path.Combine(settings.DataDirectory, "usb-error.log")));
    }

    private static async Task CopyLog(StreamReader reader, string path)
    {
        while (await reader.ReadLineAsync() is { } line)
            await File.AppendAllTextAsync(path, DateTimeOffset.Now.ToString("O") + " " + line + Environment.NewLine);
    }

    public async ValueTask DisposeAsync()
    {
        if (child is null) return;
        if (!child.HasExited) child.Kill(entireProcessTree: true);
        if (output is not null) await output;
        child.Dispose();
    }
}
