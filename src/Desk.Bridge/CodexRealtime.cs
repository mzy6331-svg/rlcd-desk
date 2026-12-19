using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

// Private stdio worker; no additional HTTP service, serial owner or credentials in arguments.
public sealed class CodexRealtime(Settings settings)
{
    public async Task Run(byte[]? pcm, int sampleRate, string? text, Action<string, string, bool> transcript,
        Func<byte[], Task> audio, Action<string> phase, CancellationToken ct, bool checkOnly = false)
    {
        var root = Directory.GetParent(settings.DataDirectory)!.FullName;
        var python = Path.Combine(root, ".tools", "voice-python", "Scripts", "python.exe");
        var worker = Path.Combine(root, "scripts", "Codex-Realtime-Worker.py");
        if (!File.Exists(python) || !File.Exists(worker)) throw new IOException("实时语音组件尚未安装，请先完成电脑端安装。");
        if (sampleRate is not (16000 or 24000) || pcm is { Length: > 1440000 } || pcm?.Length % 2 == 1)
            throw new IOException("录音格式无效或超过 30 秒。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(170));
        ct = timeout.Token;
        var info = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = root };
        info.ArgumentList.Add(worker);
        info.Environment["PYTHONUTF8"] = "1";
        using var process = Process.Start(info) ?? throw new IOException("无法启动实时语音组件。");
        using var stop = ct.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } });
        // Drain diagnostics without copying provider logs or credentials into the UI or log files.
        var stderr = Task.Run(async () => { try { while (await process.StandardError.ReadLineAsync(ct) is not null) { } } catch { } });
        try
        {
            var request = JsonSerializer.Serialize(new { action = checkOnly ? "check" : "turn", text = text ?? "",
                sampleRate, pcm = pcm is null ? "" : Convert.ToBase64String(pcm) });
            await process.StandardInput.WriteLineAsync(request.AsMemory(), ct);
            process.StandardInput.Close();
            var done = false;
            long bytes = 0;
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                ct.ThrowIfCancellationRequested();
                if (line.Length > 32768) throw new IOException("实时语音组件返回了过大的数据包。");
                using var doc = JsonDocument.Parse(line);
                var value = doc.RootElement;
                switch (value.GetProperty("type").GetString())
                {
                    case "phase": phase(value.GetProperty("value").GetString() ?? "thinking"); break;
                    case "transcript":
                        transcript(value.GetProperty("role").GetString() ?? "", value.GetProperty("text").GetString() ?? "", value.GetProperty("final").GetBoolean()); break;
                    case "audio":
                        var data = Convert.FromBase64String(value.GetProperty("pcm").GetString()!);
                        if (data.Length % 2 != 0 || data.Length > 4096 || (bytes += data.Length) > 48000 * 45)
                            throw new IOException("实时语音音频超出限制。");
                        await audio(data); break;
                    case "error": throw new IOException(value.GetProperty("message").GetString() ?? "实时语音请求失败。");
                    case "done":
                        if (!checkOnly && (bytes < 4800 || value.GetProperty("pcmBytes").GetInt64() != bytes))
                            throw new IOException("实时语音未返回完整音频。");
                        done = true; break;
                }
                if (done) break;
            }
            if (!done) throw new IOException("实时语音连接提前结束，请重试。");
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new IOException("实时语音进程异常退出。");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        { throw new IOException("实时语音组件返回了无效数据。", ex); }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            await stderr;
        }
    }
}
