using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using System.Diagnostics;
using Desk.Core;

namespace Desk.Bridge;

public sealed class VoiceService(DeskState state, CodexClient codex, CloudSpeech speech, Settings settings, CompatibleApi api, DoubaoVoice? doubao = null, PlanVoice? plan = null) : IDisposable
{
    private CancellationTokenSource? active;
    private CloudSpeech.Recognition? recognition;
    private MemoryStream? realtimeRecording;
    private readonly CodexRealtime realtime = new(settings);
    private SocketPeer? owner;
    private uint streamId;
    private int bytesRecorded;
    private int recordingRate = 16000;
    private readonly SemaphoreSlim changes = new(1);
    private readonly object gate = new();

    public async Task Begin(SocketPeer peer, uint id, CancellationToken ct, int sampleRate = 16000, bool automatic = false, bool continuation = false)
    {
        if ((settings.Assistant.Read().ChatMode == "local" || settings.Assistant.Read().ChatMode == "doubao" && settings.Agent.Read().IsPlan) && plan is not null) { await plan.Begin(peer, id, sampleRate, ct, automatic, continuation); return; }
        if (settings.Assistant.Read().ChatMode == "doubao" && doubao is not null) { await doubao.Begin(peer, id, sampleRate, ct); return; }
        await changes.WaitAsync(ct);
        CancellationTokenSource? request = null;
        try
        {
            CancellationToken token;
            lock (gate) {
            CancelCurrent(); owner = peer; streamId = id; bytesRecorded = 0;
            recordingRate = sampleRate is 16000 or 24000 ? sampleRate : throw new InvalidDataException("不支持的录音采样率。");
            active = request = CancellationTokenSource.CreateLinkedTokenSource(ct); active.CancelAfter(TimeSpan.FromMinutes(3));
            token = request.Token;
            state.Begin(id, "listening");
            }
            if (settings.Assistant.Read().ChatMode == "codex-realtime")
            {
                lock (gate) { if (active != request) return; realtimeRecording = new MemoryStream(); }
            }
            else
            {
                var recorder = await speech.Recognize(text => state.SetChat(id, question: text), token, sampleRate);
                lock (gate) {
                    if (active != request) { recorder.Dispose(); return; }
                    recognition = recorder;
                }
            }
            await peer.Json(new { type = "voice.ready", streamId = id, sampleRate }, token);
        }
        catch (Exception ex) { lock (gate) if (active == request) { state.SetChat(id, "error", error: Friendly(ex)); CancelResources(); _ = SendCancel(peer, id); } }
        finally { changes.Release(); }
    }
    public async Task Audio(SocketPeer peer, uint id, byte[] pcm)
    {
        if ((settings.Assistant.Read().ChatMode == "local" || settings.Assistant.Read().ChatMode == "doubao" && settings.Agent.Read().IsPlan) && plan is not null) { await plan.Audio(peer, id, pcm); return; }
        if (settings.Assistant.Read().ChatMode == "doubao" && doubao is not null) { await doubao.Audio(peer, id, pcm); return; }
        CloudSpeech.Recognition recorder; bool full;
        lock (gate) {
        if (owner == peer && id == streamId && realtimeRecording is not null)
        {
            if (pcm.Length % 2 != 0 || realtimeRecording.Length + pcm.Length > recordingRate * 2 * 30)
            { state.SetChat(id, "error", error: "录音超过 30 秒或格式无效。"); CancelResources(); _ = SendCancel(peer, id); }
            else realtimeRecording.Write(pcm);
            return;
        }
        if (owner != peer || id != streamId || recognition is null) return;
        recorder = recognition;
        bytesRecorded += pcm.Length;
        full = bytesRecorded > recordingRate * 2 * 30;
        }
        if (full) { _ = End(peer, id); return; }
        try { await recorder.Send(pcm); }
        catch (Exception ex) { lock (gate) if (recognition == recorder) { state.SetChat(id, "error", error: Friendly(ex)); CancelResources(); _ = SendCancel(peer, id); } }
    }
    public async Task End(SocketPeer peer, uint id)
    {
        if ((settings.Assistant.Read().ChatMode == "local" || settings.Assistant.Read().ChatMode == "doubao" && settings.Agent.Read().IsPlan) && plan is not null) { await plan.End(peer, id); return; }
        if (settings.Assistant.Read().ChatMode == "doubao" && doubao is not null) { await doubao.End(peer, id); return; }
        CloudSpeech.Recognition? recorder = null; CancellationToken token;
        byte[]? realtimePcm = null; int rate;
        lock (gate) {
        if (owner != peer || id != streamId || active is null || (recognition is null && realtimeRecording is null)) return;
        rate = recordingRate; token = active.Token;
        if (realtimeRecording is not null) { realtimePcm = realtimeRecording.ToArray(); realtimeRecording.Dispose(); realtimeRecording = null; }
        else { recorder = recognition; recognition = null; }
        }
        try
        {
            state.SetChat(id, "thinking");
            if (realtimePcm is not null) { await RealtimeRespond(peer, id, realtimePcm, rate, null, token); return; }
            var text = await recorder!.Finish();
            if (string.IsNullOrWhiteSpace(text)) { state.SetChat(id, "idle"); await SendCancel(peer, id); return; }
            await Respond(peer, id, text, token);
        }
        catch (OperationCanceledException) { state.SetChat(id, "idle"); await SendCancel(peer, id); }
        catch (Exception ex) { state.SetChat(id, "error", error: Friendly(ex)); await SendCancel(peer, id); }
        finally { recorder?.Dispose(); }
    }
    public async Task Text(string text, SocketPeer? peer, CancellationToken ct)
    {
        if (text.Length is < 1 or > 2000) throw new ArgumentException("问题需要 1–2000 个字符。");
        if ((settings.Assistant.Read().ChatMode == "local" || settings.Assistant.Read().ChatMode == "doubao" && settings.Agent.Read().IsPlan) && plan is not null) { await plan.Text(text, peer, ct); return; }
        if (settings.Assistant.Read().ChatMode == "doubao" && doubao is not null) { await doubao.Text(text, peer, ct); return; }
        await changes.WaitAsync(ct);
        uint id; CancellationToken token;
        try
        {
            lock (gate) {
            CancelCurrent(); owner = peer; streamId = id = unchecked((uint)Environment.TickCount64);
            active = CancellationTokenSource.CreateLinkedTokenSource(ct); active.CancelAfter(TimeSpan.FromMinutes(3)); token = active.Token;
            state.Begin(id, "thinking", text);
            }
        }
        finally { changes.Release(); }
        try { await Respond(peer, id, text, token); }
        catch (OperationCanceledException) { state.SetChat(id, "idle"); if (peer is not null) await SendCancel(peer, id); }
        catch (Exception ex) { state.SetChat(id, "error", error: Friendly(ex)); if (peer is not null) await SendCancel(peer, id); }
    }
    private async Task Respond(SocketPeer? peer, uint id, string text, CancellationToken ct)
    {
        if (settings.Assistant.Read().ChatMode == "codex-realtime")
        { await RealtimeRespond(peer, id, null, 24000, text, ct); return; }
        state.SetChat(id, "thinking", question: text);
        var chunks = Channel.CreateUnbounded<string>(new() { SingleReader = true, SingleWriter = true });
        using var response = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ct = response.Token;
        if (peer is not null) await peer.Json(new { type = "voice.output", streamId = id }, ct);
        var answer = new StringBuilder(); var sentence = new StringBuilder();
        var playback = Task.Run(async () =>
        {
            long bytes = 0;
            var clock = Stopwatch.StartNew(); double nextAudioMs = 0;
            try
            {
                await foreach (var chunk in chunks.Reader.ReadAllAsync(ct))
                {
                    if (peer is null || !settings.SpeechConfigured) continue;
                    state.SetChat(id, "speaking");
                    await speech.Speak(chunk, async pcm =>
                    {
                        if (pcm.Length % 2 != 0) throw new IOException("语音服务返回了不完整 PCM 数据。");
                        // Bound the amount queued ahead of the speaker, including when
                        // the cloud returns a whole sentence in one burst.
                        for (var offset = 0; offset < pcm.Length; offset += 4096)
                        {
                            var count = Math.Min(4096, pcm.Length - offset);
                            nextAudioMs = Math.Max(nextAudioMs, clock.Elapsed.TotalMilliseconds) + count / 48.0;
                            var wait = nextAudioMs - clock.Elapsed.TotalMilliseconds - 500;
                            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
                            bytes += count;
                            await peer.Send(Wire.Packet(2, id, pcm.AsSpan(offset, count)), WebSocketMessageType.Binary, ct);
                        }
                    }, ct);
                }
                if (peer is not null) await peer.Json(new { type = "voice.audioEnd", streamId = id, sampleRate = 24000, durationMs = bytes / 48 }, ct);
            }
            catch { response.Cancel(); throw; }
        }, ct);
        try
        {
            Action<string> onDelta = delta =>
            {
                if (answer.Length >= 6000) return;
                answer.Append(delta); sentence.Append(delta); state.SetChat(id, answer: answer.ToString());
                if (sentence.Length >= 120 || sentence.ToString().IndexOfAny(['。', '！', '？', '\n', '!', '?']) >= 0)
                { chunks.Writer.TryWrite(sentence.ToString()); sentence.Clear(); }
            };
            var options = settings.Assistant.Read();
            if (options.ChatMode == "codex") await codex.Ask(text, onDelta, ct);
            else await api.Ask(options, text, onDelta, ct);
            if (sentence.Length > 0) chunks.Writer.TryWrite(sentence.ToString());
        }
        catch
        {
            response.Cancel(); chunks.Writer.TryComplete();
            try { await playback; } catch (OperationCanceledException) { }
            if (peer is not null) await SendCancel(peer, id);
            throw;
        }
        finally { chunks.Writer.TryComplete(); }
        await playback;
        if (peer is null || !settings.SpeechConfigured)
        {
            state.SetChat(id, "speaking"); await Task.Delay(5000, ct); state.SetChat(id, "idle");
        }
    }
    public void Played(SocketPeer peer, uint id)
    {
        if ((settings.Assistant.Read().ChatMode == "local" || settings.Assistant.Read().ChatMode == "doubao" && settings.Agent.Read().IsPlan) && plan is not null) { plan.Played(peer, id); return; }
        if (settings.Assistant.Read().ChatMode == "doubao" && doubao is not null) { doubao.Played(peer, id); return; }
        if (owner != peer || streamId != id) return;
        _ = Task.Run(async () => { await Task.Delay(5000); state.SetChat(id, "idle"); });
    }
    public void Cancel(SocketPeer? peer = null)
    {
        plan?.Cancel(peer); doubao?.Cancel(peer);
        lock (gate) {
        if (peer is not null && owner != peer) return;
        CancelCurrent();
        }
    }
    private void CancelCurrent()
    {
        var id = streamId; CancelResources(); state.SetChat(id, "idle");
        if (owner is { } peer) _ = SendCancel(peer, id);
        owner = null;
    }
    private static async Task SendCancel(SocketPeer peer, uint id)
    {
        try { using var ct = new CancellationTokenSource(2000); await peer.Json(new { type = "voice.cancelled", streamId = id }, ct.Token); } catch { }
    }
    private async Task RealtimeRespond(SocketPeer? peer, uint id, byte[]? pcm, int rate, string? text, CancellationToken ct)
    {
        var question = new StringBuilder(text ?? ""); var answer = new StringBuilder();
        bool outputStarted = false; long bytes = 0;
        var clock = Stopwatch.StartNew(); double nextAudioMs = 0;
        await realtime.Run(pcm, rate, text, (role, value, final) =>
        {
            ct.ThrowIfCancellationRequested();
            var buffer = role is "user" or "input" ? question : answer;
            if (final) buffer.Clear();
            if (buffer.Length < 6000) buffer.Append(value[..Math.Min(value.Length, 6000 - buffer.Length)]);
            state.SetChat(id, question: question.ToString(), answer: answer.ToString());
        }, async data =>
        {
            ct.ThrowIfCancellationRequested();
            if (!outputStarted)
            {
                outputStarted = true; state.SetChat(id, "speaking");
                if (peer is not null) await peer.Json(new { type = "voice.output", streamId = id }, ct);
            }
            bytes += data.Length;
            if (peer is null) return;
            nextAudioMs = Math.Max(nextAudioMs, clock.Elapsed.TotalMilliseconds) + data.Length / 48.0;
            var wait = nextAudioMs - clock.Elapsed.TotalMilliseconds - 400;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
            await peer.Send(Wire.Packet(2, id, data), WebSocketMessageType.Binary, ct);
        }, phase => { ct.ThrowIfCancellationRequested(); state.SetChat(id, phase); }, ct);
        if (peer is not null) await peer.Json(new { type = "voice.audioEnd", streamId = id, sampleRate = 24000, durationMs = bytes / 48 }, ct);
        else state.SetChat(id, "idle");
    }
    private void CancelResources() { active?.Cancel(); recognition?.Dispose(); recognition = null; realtimeRecording?.Dispose(); realtimeRecording = null; active?.Dispose(); active = null; }
    private static string Friendly(Exception ex) => ex is OperationCanceledException ? "请求已取消或超时" : ex is WebSocketException ? "云端语音连接失败，请检查网络和密钥" : ex.Message;
    public void Dispose() { lock (gate) CancelResources(); }
}

