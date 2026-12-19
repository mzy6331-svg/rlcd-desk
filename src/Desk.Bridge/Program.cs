using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Desk.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Desk.Bridge;

public static class Program
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<SocketPeer, bool> peers = new();
    private static WebSocket? pluginSocket;
    private static byte[] latestPng = [], latestMono = new byte[Wire.FrameBytes];

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var rootArgument = Array.IndexOf(args, "--root");
            var root = rootArgument >= 0 && rootArgument + 1 < args.Length ? Path.GetFullPath(args[rootArgument + 1]) : Directory.GetCurrentDirectory();
            var settings = Settings.Load(root);
            if (args.Contains("--probe-metrics"))
            {
                using var metrics = new NativeMetrics(settings.PreferredGpu); _ = metrics.Read(); Thread.Sleep(1100);
                Console.WriteLine(JsonSerializer.Serialize(metrics.Read(), JsonOptions)); return 0;
            }
            if (args.Contains("--no-tray")) { Run(settings, CancellationToken.None).GetAwaiter().GetResult(); return 0; }
            ApplicationConfiguration.Initialize();
            using var stop = new CancellationTokenSource();
            using var icon = new NotifyIcon { Icon = SystemIcons.Application, Text = "RLCD 桌面助手", Visible = true };
            using var menu = new ContextMenuStrip();
            menu.Items.Add("打开设备预览", null, (_, _) => OpenPreview(settings.Port));
            menu.Items.Add("退出", null, (_, _) => { stop.Cancel(); Application.ExitThread(); });
            icon.ContextMenuStrip = menu; icon.DoubleClick += (_, _) => OpenPreview(settings.Port);
            var running = Run(settings, stop.Token);
            _ = running.ContinueWith(task =>
            {
                if (task.IsFaulted) Console.Error.WriteLine(task.Exception?.GetBaseException().Message);
            }, TaskScheduler.Default);
            Application.Run(); stop.Cancel(); running.GetAwaiter().GetResult(); return 0;
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
    private static void OpenPreview(int port) => Process.Start(new ProcessStartInfo($"http://127.0.0.1:{port}") { UseShellExecute = true });

    private static async Task Run(Settings settings, CancellationToken stop)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"), Args = [] });
        builder.Logging.ClearProviders(); builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.WebHost.UseUrls(settings.EnableLan ? $"http://0.0.0.0:{settings.Port}" : $"http://127.0.0.1:{settings.Port}");
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
        await using var app = builder.Build();
        await using var usb = new UsbBridgeProcess(settings);
        var state = new DeskState(settings);
        using var metrics = new NativeMetrics(settings.PreferredGpu);
        var computerAudio = new WindowsAudio();
        var applications = new WindowsApplications();
        using var weather = new WeatherService(settings.DataDirectory);
        var temperatures = new TemperatureService(settings.DataDirectory);
        await using var codex = new CodexClient(settings);
        using var compatible = new CompatibleApi();
        using var memory = new AgentMemory(settings.DataDirectory);
        using var ark = new ArkModel(settings.Agent, settings.Assistant);
        var localSpeech = new LocalSpeech(settings);
        using var search = new WebSearch(settings.Agent, directory: settings.DataDirectory);
        var commands = new DeviceCommands();
        await using var agent = new AgentRouter(settings, state, memory, ark, commands, computerAudio, applications, search);
        using var doubao = new DoubaoVoice(settings, state, agent);
        using var plan = new PlanVoice(settings, state, agent);
        using var voice = new VoiceService(state, codex, new CloudSpeech(settings, compatible), settings, compatible, doubao, plan);
        var renderer = new ScreenRenderer();
        AgentEndpoints.Map(app, settings, memory, voice, ark);
        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";
            var local = context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);
            if (context.Request.Path != "/ws/device" && !local) { context.Response.StatusCode = 403; return; }
            if (context.Request.Path != "/ws/music" && context.Request.Headers.TryGetValue("Origin", out var origin) && origin != $"http://{context.Request.Host}")
            { context.Response.StatusCode = 403; return; }
            // Reject browser DNS rebinding for local administrative endpoints.
            if (context.Request.Path != "/ws/device" && context.Request.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]"))
            { context.Response.StatusCode = 403; return; }
            if (context.Request.Method == "POST" && context.Request.Headers["X-Desk-Client"] != "preview")
            { context.Response.StatusCode = 403; return; }
            if (context.Request.Path.StartsWithSegments("/api/agent") || context.Request.Path.StartsWithSegments("/api/memory") ||
                context.Request.Path.StartsWithSegments("/api/search") || context.Request.Path.StartsWithSegments("/api/browser"))
            {
                var feature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = 32768;
            }
            await next();
        });
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
        app.UseDefaultFiles(); app.UseStaticFiles();
        app.MapGet("/api/state", () => state.Read());
        app.MapGet("/api/local/status", async (HttpContext context) => new {
            modelReady = await LocalSpeech.ModelReady(context.RequestAborted),
            asrReady = await LocalSpeech.AsrReady(context.RequestAborted), ttsReady = File.Exists(Path.Combine(Directory.GetParent(settings.DataDirectory)!.FullName,"scripts","Local-Speech.ps1")),
            model = "Qwen3.5 9B · 本机常驻", voice = LocalSpeech.Voice
        });
        app.MapGet("/api/diagnostics/voice", () => VoiceDiagnostics.Read(settings.DataDirectory));
        app.MapGet("/api/desktop/context", () => DesktopContext.View(state.Read()));
        app.MapGet("/api/applications", () => applications.List());
        app.MapGet("/api/search/latest", () => Results.Text(JsonSerializer.Serialize(search.Latest, JsonOptions), "application/json"));
        app.MapGet("/api/search/config", () => new { enabled = search.ProviderEnabled });
        app.MapPost("/api/search/config", async (HttpContext context) =>
        {
            try
            {
                var input = await context.Request.ReadFromJsonAsync<SearchConfigInput>(context.RequestAborted);
                if (input is null) return Results.BadRequest(new { error = "请选择是否启用联网搜索。" });
                search.Enable(input.Enabled);
                return Results.Ok(new { enabled = search.ProviderEnabled });
            }
            catch (JsonException) { return Results.BadRequest(new { error = "搜索设置格式无效。" }); }
        });
        app.MapPost("/api/search", async (HttpContext context) =>
        {
            try
            {
                var input = await context.Request.ReadFromJsonAsync<SearchInput>(context.RequestAborted);
                var result = await agent.Lookup(WebSearch.Query(input?.Query), context.RequestAborted);
                return Results.Json(result, statusCode: result.Error is null ? 200 : 502);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            { return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "请输入搜索关键词。" }); }
        });
        app.MapPost("/api/browser/search", async (HttpContext context) =>
        {
            try
            {
                var input = await context.Request.ReadFromJsonAsync<SearchInput>(context.RequestAborted);
                return Results.Ok(new { status = applications.Search(WebSearch.Query(input?.Query), context.RequestAborted) });
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            { return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "请输入搜索关键词。" }); }
        });
        app.MapPost("/api/applications/{id}/open", (string id, HttpContext context) =>
        {
            try { return Results.Ok(new { status = applications.Open(id, context.RequestAborted) }); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (IOException ex) { return Results.Json(new { error = ex.Message }, statusCode: 502); }
        });
        app.MapPost("/api/temperature/enable", async () =>
        {
            try { return Results.Ok(new { status = await Task.Run(temperatures.Enable) }); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return Results.Json(new { error = ex is IOException ? ex.Message : "温度采集器启动失败，请重新尝试。" }, statusCode: 502); }
        });
        app.MapPost("/api/computer/volume", async (HttpContext context) =>
        {
            try {
                var input = await context.Request.ReadFromJsonAsync<ComputerVolumeInput>(context.RequestAborted) ?? throw new InvalidDataException("请填写电脑音量。");
                var result = computerAudio.Set(input.Value, input.Step, input.Muted); state.SetComputerAudio(result);
                return Results.Ok(result);
            } catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException) {
                return Results.Json(new { error = ex is JsonException ? "电脑音量格式无效。" : ex.Message }, statusCode: ex is InvalidDataException or JsonException ? 400 : 502);
            }
        });
        app.MapGet("/api/assistant/config", () => settings.Assistant.View());
        app.MapPost("/api/assistant/config", async (HttpContext context) =>
        {
            try {
                if (context.Request.ContentLength is > 32768) return Results.BadRequest(new { error = "配置内容过大。" });
                var data = new byte[32769];
                var size = await context.Request.Body.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false, cancellationToken: context.RequestAborted);
                if (size > 32768) return Results.BadRequest(new { error = "配置内容过大。" });
                var input = JsonSerializer.Deserialize<AssistantInput>(data.AsSpan(0, size), JsonOptions);
                if (input is null) return Results.BadRequest(new { error = "配置为空。" });
                if (input.ChatMode == "doubao" && !settings.Agent.Read().Configured)
                    return Results.BadRequest(new { error = "请先在下方保存豆包所选服务的凭据，并完成连接测试。" });
                settings.Assistant.Save(input); voice.Cancel();
                return Results.Ok(new { status = "配置已保存并生效，无需重刷开发板。", config = settings.Assistant.View() });
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or CryptographicException or IOException) {
                return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "配置保存失败，请检查字段和当前 Windows 用户权限。" });
            }
        });
        app.MapPost("/api/assistant/test/{kind}", async (string kind, HttpContext context) =>
        {
            if (kind is not ("chat" or "asr" or "tts")) return Results.BadRequest(new { error = "未知的测试类型。" });
            if (!settings.Assistant.Configured) return Results.BadRequest(new { error = "请先保存接口配置。" });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted); timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try {
                var options = settings.Assistant.Read();
                if(options.ChatMode=="local")
                {
                    if(kind=="chat")return Results.Ok(new {status="本地聊天接口已返回文字。",answer=await ark.Complete("你是中文桌面助手，只用一句话回答。","七加八等于几？",timeout.Token)});
                    if(kind=="asr")
                    {
                        using var recognition=localSpeech.Recognize(16000,timeout.Token);await recognition.Audio(new byte[6400]);_ =await recognition.Finish();
                        return Results.Ok(new {status="本地识别服务已接受静音测试；真实识别请使用开发板 KEY。"});
                    }
                    using var pcm=new MemoryStream();await localSpeech.Speak("运哥你好，我是本地运行的小豆包。",bytes=>{pcm.Write(bytes);return Task.CompletedTask;},timeout.Token);
                    return Results.Bytes(CompatibleApi.Wave(pcm.ToArray(),24000),"audio/wav");
                }
                if (options.ChatMode == "doubao") return Results.BadRequest(new { error = "请使用下方豆包连接测试按钮。" });
                if (options.ChatMode == "codex-realtime")
                {
                    if (kind == "asr") return Results.BadRequest(new { error = "此模式使用一体语音，请按住开发板实体 KEY 说话后松开测试。" });
                    timeout.CancelAfter(TimeSpan.FromSeconds(170));
                    var answer = new StringBuilder(); using var pcm = new MemoryStream();
                    await new CodexRealtime(settings).Run(null, 24000, "请只用中文说：你好，开发板语音连接成功。",
                        (role, value, final) => { if (role is "user" or "input") return; if (final) answer.Clear(); if (answer.Length < 6000) answer.Append(value); },
                        data => { pcm.Write(data); return Task.CompletedTask; }, _ => { }, timeout.Token);
                    return Results.Bytes(CompatibleApi.Wave(pcm.ToArray(), 24000), "audio/wav");
                }
                if (kind == "chat") {
                    var answer = new StringBuilder();
                    if (options.ChatMode == "codex") await codex.Ask("只回复：连接成功。", text => answer.Append(text), timeout.Token);
                    else await compatible.Ask(options, "只回复：连接成功。", text => answer.Append(text), timeout.Token, test: true);
                    return Results.Ok(new { status = "聊天接口已返回文字。", answer = answer.ToString() });
                }
                if (kind == "asr") {
                    _ = await compatible.Transcribe(options, new byte[8000], 16000, timeout.Token);
                    return Results.Ok(new { status = "识别接口已接受测试音频并返回有效结果；真实识别效果请按 KEY 测试。" });
                }
                if (kind == "tts") {
                    using var pcm = new MemoryStream();
                    await compatible.Speak(options, "语音连接测试。", bytes => { if (pcm.Length + bytes.Length > 48000 * 20) throw new IOException("测试音频过长。"); pcm.Write(bytes); return Task.CompletedTask; }, timeout.Token);
                    return Results.Bytes(CompatibleApi.Wave(pcm.ToArray(), 24000), "audio/wav");
                }
                return Results.BadRequest(new { error = "未知的测试类型。" });
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or CryptographicException) {
                return Results.Json(new { error = ex is IOException ? ex.Message : "连接测试超时、取消或密钥无法解密。" }, statusCode: 502);
            }
        });
        app.MapGet("/api/frame.png", () => Results.Bytes(Volatile.Read(ref latestPng), "image/png"));
        app.MapGet("/api/frame.bin", () => Results.Bytes(Wire.Packet(1, 0, Volatile.Read(ref latestMono)), "application/octet-stream"));
        app.MapGet("/api/health", () => new { version = "0.1.0", protocol = Wire.Version, speechConfigured = settings.SpeechConfigured, lanEnabled = settings.EnableLan });
        app.MapPost("/api/codex/check", async () =>
        {
            try {
                if (settings.Assistant.Read().ChatMode == "codex-realtime")
                {
                    await new CodexRealtime(settings).Run(null, 24000, null, (_, _, _) => { }, _ => Task.CompletedTask, _ => { }, app.Lifetime.ApplicationStopping, checkOnly: true);
                    return Results.Ok(new { status = "原生 ChatGPT 登录可读取；请测试语音连接确认服务可用。" });
                }
                return Results.Ok(new { status = await codex.CheckAccount(app.Lifetime.ApplicationStopping) });
            }
            catch (Exception ex) { return Results.Json(new { error = ex.Message }, statusCode: 503); }
        });
        app.MapPost("/api/chat", async (HttpContext context) =>
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var text = doc.RootElement.GetProperty("text").GetString() ?? "";
            if (text.Length is < 1 or > 2000) return Results.BadRequest(new { error = "请输入 1–2000 字的问题。" });
            _ = voice.Text(text, peers.FirstOrDefault(p => p.Value).Key ?? peers.Keys.FirstOrDefault(), app.Lifetime.ApplicationStopping);
            return Results.Accepted();
        });
        app.MapPost("/api/cancel", () => { voice.Cancel(); return Results.Ok(); });
        app.MapPost("/api/device/volume", async (HttpContext context) =>
        {
            try {
                using var json = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                if (!json.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n) || n is < 0 or > 100)
                    return Results.BadRequest(new { error = "音量必须为 0–100。" });
                var peer = peers.FirstOrDefault(p => p.Value).Key;
                if (peer is null || state.Read().Device.Volume is null) return Results.BadRequest(new { error = "请连接支持音量控制的新固件。" });
                return Results.Json(await commands.Volume(peer, 0, n, context.RequestAborted));
            } catch (Exception ex) when (ex is IOException or WebSocketException or JsonException or OperationCanceledException)
            { return Results.Json(new { error = ex is IOException ? ex.Message : "音量设置未完成。" }, statusCode: 502); }
        });
        app.Map("/ws/music", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest || !TokenMatches(context.Request.Query["token"], settings.PluginToken)) { context.Response.StatusCode = 401; return; }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            Interlocked.Exchange(ref pluginSocket, socket)?.Abort();
            var musicPeer = new SocketPeer(socket); commands.AttachMusic(musicPeer);
            state.SetPluginStatus("已连接，等待客户端数据");
            using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            async Task PollMusic()
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                    while (await timer.WaitForNextTickAsync(heartbeatStop.Token))
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(heartbeatStop.Token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(2));
                        await musicPeer.Json(new { v = Wire.Version, type = "heartbeat.request" }, timeout.Token);
                    }
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
                { if (!heartbeatStop.IsCancellationRequested) socket.Abort(); }
            }
            var heartbeat = PollMusic();
            try
            {
                while (await SocketPeer.Receive(socket, context.RequestAborted) is { } message)
                {
                    if (message.Type != WebSocketMessageType.Text) continue;
                    using var doc = JsonDocument.Parse(message.Data); var m = doc.RootElement;
                    if (!m.TryGetProperty("v", out var v) || v.GetInt32() != Wire.Version) throw new InvalidDataException("不支持的插件协议版本。");
                    string Str(string key) => m.TryGetProperty(key, out var s) ? s.GetString() ?? "" : "";
                    long Num(string key) => m.TryGetProperty(key, out var n) && n.TryGetInt64(out var value) ? value : 0;
                    switch (Str("type"))
                    {
                        case "hello": state.SetPluginStatus(Str("status")); break;
                        case "command.result": commands.Result(musicPeer, m); break;
                        case "heartbeat": state.Media.Touch(); break;
                        case "track": state.Media.SetTrack(Str("trackId"), Str("title"), Str("artist"), Num("durationMs")); break;
                        case "playback": state.Media.SetPlayback(Str("trackId"), Num("positionMs"), m.TryGetProperty("playing", out var p) && p.ValueKind == JsonValueKind.True); break;
                        case "lyrics": state.Media.SetLyrics(Str("trackId"), Str("lrc"), Str("status")); break;
                        case "diagnostic": state.SetPluginStatus(Str("status")); break;
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or JsonException or InvalidDataException) { }
            finally
            {
                heartbeatStop.Cancel(); await heartbeat;
                if (Interlocked.CompareExchange(ref pluginSocket, null, socket) == socket)
                { commands.AttachMusic(null); state.Media.Disconnect(); state.SetPluginStatus("网易云插件已断开"); }
            }
        });
        async Task Device(HttpContext context, bool physical)
        {
            if (!context.WebSockets.IsWebSocketRequest || (physical && !TokenMatches(context.Request.Query["token"], settings.DeviceToken)))
            { context.Response.StatusCode = 401; return; }
            using var socket = await context.WebSockets.AcceptWebSocketAsync(); var peer = new SocketPeer(socket); peers[peer] = physical;
            using var session = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping);
            try
            {
                await peer.Json(new { type = "hello", v = Wire.Version, width = Wire.Width, height = Wire.Height, inputSampleRate = 16000, outputSampleRate = 24000 }, session.Token);
                while (await SocketPeer.Receive(socket, session.Token) is { } message)
                {
                    if (message.Type == WebSocketMessageType.Binary)
                    {
                        if (Wire.TryParse(message.Data, out var kind, out var id) && kind == 2) await voice.Audio(peer, id, message.Data[12..]);
                        continue;
                    }
                    using var doc = JsonDocument.Parse(message.Data); var m = doc.RootElement;
                    var type = m.GetProperty("type").GetString();
                    var stream = m.TryGetProperty("streamId", out var sid) ? sid.GetUInt32() : 0;
                    switch (type)
                    {
                        case "device.volume.result": commands.Result(peer, m); break;
                        case "heartbeat":
                            if (physical) state.SetDevice(peer, m.TryGetProperty("temperature", out var t) && t.TryGetDouble(out var temp) ? temp : null,
                                m.TryGetProperty("humidity", out var h) && h.TryGetDouble(out var hum) ? hum : null,
                                m.TryGetProperty("transport", out var tr) && tr.ValueKind == JsonValueKind.String ? tr.GetString() ?? "" : "",
                                m.TryGetProperty("wifi", out var wi) && wi.ValueKind == JsonValueKind.String ? wi.GetString() ?? "" : "",
                                m.TryGetProperty("volume", out var volume) && volume.TryGetInt32(out var vol) && vol is >= 0 and <= 100 ? vol : null,
                                m.TryGetProperty("wakeCapable", out var wake) && wake.ValueKind == JsonValueKind.True,
                                m.TryGetProperty("wakeEnabled", out var wakeOn) && wakeOn.ValueKind == JsonValueKind.True);
                            if (physical && m.TryGetProperty("transport", out var transport) && transport.ValueKind == JsonValueKind.String && transport.GetString() == "usb" &&
                                m.TryGetProperty("wakeCapable", out var capable) && capable.ValueKind == JsonValueKind.True &&
                                m.TryGetProperty("wakeEnabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                                enabled.GetBoolean() != settings.Agent.Read().WakeEnabled)
                                await peer.Json(new { type = "device.wake", enabled = settings.Agent.Read().WakeEnabled }, session.Token);
                            break;
                        case "voice.begin": await voice.Begin(peer, stream, session.Token,
                            m.TryGetProperty("sampleRate", out var sr) && sr.TryGetInt32(out var rate) ? rate : 16000,
                            physical && m.TryGetProperty("automatic", out var autoRecord) && autoRecord.ValueKind == JsonValueKind.True,
                            physical && m.TryGetProperty("continuation", out var followUp) && followUp.ValueKind == JsonValueKind.True); break;
                        case "voice.end": _ = voice.End(peer, stream); break;
                        case "voice.cancel": voice.Cancel(peer); break;
                        case "voice.played": voice.Played(peer, stream); break;
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or JsonException or InvalidDataException) { }
            finally { session.Cancel(); voice.Cancel(peer); peers.TryRemove(peer, out _); if (physical) state.RemoveDevice(peer); }
        }
        app.Map("/ws/device", context => Device(context, true));
        app.Map("/ws/preview", context => Device(context, false));
        var loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500)); uint seq = 0;
            do
            {
                if ((seq & 1) == 0) {
                    var temperature = temperatures.Read();
                    state.SetMetrics(metrics.Read() with { CpuTemperature = temperature.Cpu, GpuTemperature = temperature.Gpu, CpuTemperatureStatus = temperature.CpuStatus });
                    state.SetWeather(weather.Read());
                    state.SetComputerAudio(computerAudio.Read());
                }
                var rendered = renderer.Render(state.Read());
                Volatile.Write(ref latestPng, rendered.Png); Volatile.Write(ref latestMono, rendered.Mono);
                var packet = Wire.Packet(1, ++seq, rendered.Mono);
                await Task.WhenAll(peers.Select(async entry =>
                {
                    if (!entry.Value) return;
                    try { using var timeout = new CancellationTokenSource(1000); await entry.Key.Send(packet, WebSocketMessageType.Binary, timeout.Token); }
                    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
                }));
            } while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping));
        }, app.Lifetime.ApplicationStopping);
        var background = Task.WhenAll(weather.Run(app.Lifetime.ApplicationStopping), temperatures.Run(app.Lifetime.ApplicationStopping));
        try { await app.RunAsync(stop); }
        finally { voice.Cancel(); try { await Task.WhenAll(loop, background); } catch (OperationCanceledException) { } }
    }
    private static bool TokenMatches(string? supplied, string expected)
    {
        if (supplied is null || supplied.Length != expected.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(expected));
    }
    private sealed record ComputerVolumeInput(int? Value = null, int? Step = null, bool? Muted = null);
    private sealed record SearchInput(string? Query);
    private sealed record SearchConfigInput(bool Enabled);
}
