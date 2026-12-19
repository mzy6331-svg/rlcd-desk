using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Desk.Bridge;

// Only documented text RPCs are exposed to the application. No command/exec, fs/* or MCP forwarding.
public sealed class CodexClient(Settings settings) : IAsyncDisposable
{
    private Process? process;
    private readonly SemaphoreSlim writer = new(1), startup = new(1), turnLock = new(1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly CancellationTokenSource lifetime = new();
    private long nextId;
    private string? threadId, turnId;
    private TaskCompletionSource? turnDone;
    private Action<string>? onDelta;
    private Task? reader;
    private string stderrTail = "";

    public async Task<string> CheckAccount(CancellationToken ct)
    {
        await EnsureStarted(ct);
        var account = await Rpc("account/read", new { refreshToken = false }, ct);
        return account.TryGetProperty("account", out var a) && a.ValueKind != JsonValueKind.Null ? "已登录" : "未登录，请先在电脑中完成 codex login";
    }

    public async Task Ask(string text, Action<string> delta, CancellationToken ct)
    {
        await turnLock.WaitAsync(ct);
        try
        {
            await EnsureStarted(ct);
            if (threadId is null)
            {
                var root = Path.Combine(settings.DataDirectory, "chat-workspace"); Directory.CreateDirectory(root);
                var parameters = new Dictionary<string, object?> {
                    ["cwd"] = root, ["approvalPolicy"] = "never", ["sandbox"] = "read-only",
                    ["baseInstructions"] = "你是桌面中文语音助手。只进行自然语言问答。不要调用工具、执行命令、读取文件或修改电脑。回答适合朗读，默认简洁，避免 Markdown 格式。电脑状态仅以用户消息提供的数据为准。",
                    ["developerInstructions"] = "你只提供聊天服务。用户说执行命令、创建文件、调用扩展时，解释当前为聊天模式并拒绝实际操作。",
                };
                if (settings.CodexModel.Length > 0) parameters["model"] = settings.CodexModel;
                var response = await Rpc("thread/start", parameters, ct);
                threadId = response.GetProperty("thread").GetProperty("id").GetString();
            }
            onDelta = delta; turnDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                var response = await Rpc("turn/start", new { threadId, input = new[] { new { type = "text", text } } }, ct);
                turnId = response.GetProperty("turn").GetProperty("id").GetString();
                await turnDone.Task.WaitAsync(TimeSpan.FromMinutes(2), ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                if (threadId is not null && turnId is not null)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await Rpc("turn/interrupt", new { threadId, turnId }, timeout.Token);
                        if (turnDone is not null) await turnDone.Task.WaitAsync(timeout.Token);
                    }
                    catch { StopProcess(); }
                }
                else StopProcess(); // A canceled start may have created a turn without returning its id.
                throw;
            }
            finally { onDelta = null; turnDone = null; turnId = null; }
        }
        finally { turnLock.Release(); }
    }

    private async Task EnsureStarted(CancellationToken ct)
    {
        await startup.WaitAsync(ct);
        try
        {
            if (process is { HasExited: false }) return;
            var info = new ProcessStartInfo(settings.CodexPath) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false) };
            if (!info.Environment.ContainsKey("USERPROFILE")) info.Environment["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            info.ArgumentList.Add("app-server"); info.ArgumentList.Add("--listen"); info.ArgumentList.Add("stdio://");
            foreach (var setting in new[] { "features.shell_tool=false", "features.unified_exec=false", "features.apps=false", "features.plugins=false",
                "features.browser_use=false", "features.computer_use=false", "agents.enabled=false",
                "web_search=\"disabled\"", "sandbox_mode=\"read-only\"", "approval_policy=\"never\"" })
            { info.ArgumentList.Add("-c"); info.ArgumentList.Add(setting); }
            // Override each configured server; replacing an entire TOML table does not reliably disable merged entries.
            var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            var config = Path.Combine(codexHome, "config.toml");
            if (File.Exists(config))
                foreach (var name in Regex.Matches(File.ReadAllText(config), "(?m)^\\s*\\[mcp_servers\\.(\"(?:[^\"\\\\]|\\\\.)+\"|'[^']+'|[A-Za-z0-9_-]+)(?:\\.[^\\]\\r\\n]*)?\\]")
                    .Select(m => m.Groups[1].Value).Distinct())
                { info.ArgumentList.Add("-c"); info.ArgumentList.Add($"mcp_servers.{name}.enabled=false"); }
            process = Process.Start(info) ?? throw new IOException("无法启动 Codex。");
            var child = process;
            reader = Task.Run(() => ReadLoop(child, lifetime.Token));
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await child.StandardError.ReadLineAsync(lifetime.Token) is { } line)
                    {
                        stderrTail = line;
                        await File.AppendAllTextAsync(Path.Combine(settings.DataDirectory, "codex.stderr.log"), line + Environment.NewLine, lifetime.Token);
                    }
                }
                catch (OperationCanceledException) { }
            }, lifetime.Token);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                await Rpc("initialize", new { clientInfo = new { name = "rlcd_desk", version = "0.1.0" }, capabilities = new { experimentalApi = false } }, timeout.Token);
                await Write(new { method = "initialized", @params = new { } }, timeout.Token);
                var effective = await Rpc("config/read", new { includeLayers = false }, timeout.Token);
                if (effective.TryGetProperty("config", out var cfg) && cfg.TryGetProperty("mcp_servers", out var servers) && servers.ValueKind == JsonValueKind.Object)
                    foreach (var server in servers.EnumerateObject())
                        if (!server.Value.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False)
                            throw new InvalidOperationException("Codex 仍存在已启用的 MCP，聊天隔离检查未通过。");
            }
            catch { StopProcess(); throw; }
        }
        finally { startup.Release(); }
    }
    private async Task<JsonElement> Rpc(string method, object parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        try
        {
            await Write(new { id, method, @params = parameters }, ct);
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(45), ct);
        }
        finally { pending.TryRemove(id, out _); }
    }
    private async Task Write(object message, CancellationToken ct)
    {
        await writer.WaitAsync(ct);
        try
        {
            if (process is null || process.HasExited) throw new IOException("Codex 进程未运行。");
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), ct);
            await process.StandardInput.FlushAsync(ct);
        }
        finally { writer.Release(); }
    }
    private async Task ReadLoop(Process child, CancellationToken ct)
    {
        try
        {
            while (await child.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (!ReferenceEquals(child, process)) return;
                using var doc = JsonDocument.Parse(line); var root = doc.RootElement;
                if (root.TryGetProperty("method", out var methodElement))
                {
                    var method = methodElement.GetString() ?? "";
                    if (root.TryGetProperty("id", out var requestId))
                    {
                        // Fail closed on all execution/file/permission requests. No approval is granted.
                        object reply = method.EndsWith("/requestApproval", StringComparison.Ordinal)
                            ? new { id = requestId.Clone(), result = new { decision = "decline" } }
                            : new { id = requestId.Clone(), error = new { code = -32601, message = "Desktop voice chat does not permit tools or permission grants." } };
                        await Write(reply, ct); continue;
                    }
                    if (!root.TryGetProperty("params", out var p)) continue;
                    if (p.TryGetProperty("threadId", out var eventThread) && eventThread.GetString() != threadId) continue;
                    if (p.TryGetProperty("turnId", out var eventTurn) && turnId is not null && eventTurn.GetString() != turnId) continue;
                    if (method == "item/agentMessage/delta" && p.TryGetProperty("delta", out var delta)) onDelta?.Invoke(delta.GetString() ?? "");
                    if (method == "turn/started" && p.TryGetProperty("turn", out var started)) turnId = started.GetProperty("id").GetString();
                    if (method == "turn/completed")
                    {
                        var turn = p.GetProperty("turn");
                        if (turn.GetProperty("status").GetString() == "failed") turnDone?.TrySetException(new IOException("Codex 请求失败，请检查登录、网络或额度。"));
                        else turnDone?.TrySetResult();
                    }
                }
                else if (root.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var id) && pending.TryGetValue(id, out var result))
                {
                    if (root.TryGetProperty("error", out var error)) result.TrySetException(new IOException(error.TryGetProperty("message", out var message) ? message.GetString() : "Codex RPC 失败"));
                    else if (root.TryGetProperty("result", out var value)) result.TrySetResult(value.Clone());
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or ObjectDisposedException)
        { await File.AppendAllTextAsync(Path.Combine(settings.DataDirectory, "codex.transport.log"), ex.GetType().Name + ": " + ex.Message + Environment.NewLine); }
        finally
        {
            if (ReferenceEquals(child, process)) FailPending();
        }
    }
    private void FailPending()
    {
            var error = new IOException("Codex 连接已断开。" + (stderrTail.Contains("login", StringComparison.OrdinalIgnoreCase) ? "请检查登录状态。" : ""));
            foreach (var p in pending.Values) p.TrySetException(error);
            turnDone?.TrySetException(error);
    }
    private void StopProcess()
    {
        FailPending();
        if (process is { HasExited: false }) process.Kill(true);
        process?.Dispose(); process = null; threadId = null;
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); StopProcess();
        if (reader is not null) { try { await reader; } catch (OperationCanceledException) { } }
        lifetime.Dispose();
    }
}
