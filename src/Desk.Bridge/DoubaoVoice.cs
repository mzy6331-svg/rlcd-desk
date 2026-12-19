using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Desk.Core;

namespace Desk.Bridge;

public sealed class DoubaoVoice(Settings settings, DeskState state, AgentRouter agent) : IDisposable
{
    private sealed class Turn(SocketPeer? peer, uint id, int rate)
    {
        public readonly SocketPeer? Peer = peer;
        public readonly uint Id = id;
        public readonly PcmResampler Resampler = new(rate);
        public readonly StringBuilder Segments = new(), Answer = new();
        public string Partial = "", Question = "", TtsType = "";
        public bool InputEnded, Replayed, QueryConfirmed, Custom, Routed, AcceptAudio, OutputStarted, AudioEnded, Played, Exit;
        public Task<AgentReply>? Routing;
        public long Bytes, Recorded;
        public double NextAudioMs;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public long ReleasedAt, FirstAudioAt;
    }
    private DoubaoConnection? connection;
    private CancellationTokenSource? lifetime;
    private Task? receiver;
    private Turn? current;
    private readonly SemaphoreSlim operations = new(1);
    private CancellationTokenSource? idle;
    private bool disposed;
    public bool Active => current is { Played: false };
    public event Action<bool>? PlaybackFinished;

    public async Task Begin(SocketPeer peer, uint id, int rate, CancellationToken ct)
    {
        await operations.WaitAsync(ct);
        try
        {
            idle?.Cancel();
            if (current is { Played: false }) Cancel();
            var turn = new Turn(peer, id, rate); current = turn;
            state.Begin(id, "connecting");
            await Connect(ct);
            state.SetChat(id, "listening");
            await peer.Json(new { type = "voice.ready", streamId = id, sampleRate = rate }, ct);
            _ = Duck(true);
        }
        catch (Exception ex) { Fail(ex); }
        finally { operations.Release(); }
    }
    private async Task Connect(CancellationToken ct)
    {
        if (connection is { Open: true }) return;
        lifetime?.Cancel(); connection?.Dispose(); lifetime?.Dispose();
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var created = new DoubaoConnection(); connection = created;
        await created.Connect(settings.Agent.Read(), agent.Context, lifetime.Token, agent.RoleName);
        receiver = Receive(created, lifetime.Token);
    }
    public async Task Audio(SocketPeer peer, uint id, byte[] pcm)
    {
        var turn = current; var link = connection; var token = lifetime?.Token ?? new CancellationToken(true);
        if (turn is null || turn.Peer != peer || turn.Id != id || turn.InputEnded || link is null) return;
        try
        {
            if (pcm.Length % 2 != 0 || (turn.Recorded += pcm.Length) > 24000 * 2 * 30) throw new InvalidDataException("录音格式无效或超过 30 秒。");
            var converted = turn.Resampler.Convert(pcm);
            if (converted.Length > 0) await link.Audio(converted, token);
        }
        catch (Exception ex) { if (current == turn) Fail(ex); }
    }
    public async Task End(SocketPeer peer, uint id)
    {
        var turn = current; var link = connection; var token = lifetime?.Token ?? new CancellationToken(true);
        if (turn is null || turn.Peer != peer || turn.Id != id || turn.InputEnded || link is null) return;
        turn.InputEnded = true; turn.ReleasedAt = turn.Clock.ElapsedMilliseconds; state.SetChat(id, "thinking");
        try
        {
            // Supply enough trailing silence for server VAD; this is not saved or replayed in real time.
            for (var i = 0; i < 60 && current == turn && !turn.OutputStarted; i++) await link.Audio(new byte[640], token);
            await Task.Delay(1400, token);
            if (current != turn || turn.Routing is not null || turn.Played) return;
            turn.Question = (turn.Segments.ToString() + turn.Partial).Trim();
            if (turn.Question.Length == 0) { Fail(new IOException("没有听清，请靠近麦克风再说一次。")); return; }
            // A long pause while KEY was held may have ended ASR before release.
            turn.Replayed = true;
            turn.Routing = agent.Route(turn.Question, turn.Peer, turn.Id, token);
            await link.Event(501, new { content = turn.Question }, token);
        }
        catch (Exception ex) { if (current == turn) Fail(ex); }
    }
    public async Task Text(string text, SocketPeer? peer, CancellationToken ct)
    {
        await operations.WaitAsync(ct);
        try
        {
            idle?.Cancel(); if (current is { Played: false }) Cancel();
            var turn = new Turn(peer, unchecked((uint)Environment.TickCount64), 16000) { InputEnded = true, Replayed = true, Question = text };
            current = turn; state.Begin(turn.Id, "connecting", text);
            await Connect(ct);
            var token = lifetime!.Token;
            turn.Routing = agent.Route(text, peer, turn.Id, token);
            await connection!.Event(501, new { content = text }, token);
            _ = Duck(true);
        }
        catch (Exception ex) { Fail(ex); }
        finally { operations.Release(); }
    }
    private async Task Receive(DoubaoConnection link, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var message = await link.Receive(ct);
                var turn = current;
                if (turn is null || turn.Played || connection != link) continue;
                using var document = message.Event == 352 ? null : JsonDocument.Parse(message.Payload);
                var data = document?.RootElement ?? default;
                string Str(string key) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                switch (message.Event)
                {
                    case 451:
                        if (data.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
                        {
                            turn.Partial = results[0].GetProperty("text").GetString() ?? "";
                            state.SetChat(turn.Id, question: turn.Segments.ToString() + turn.Partial);
                        }
                        break;
                    case 459:
                        turn.Segments.Append(turn.Partial); turn.Partial = "";
                        turn.Question = turn.Segments.ToString();
                        if (turn.InputEnded && turn.Routing is null && turn.Question.Length > 0)
                            turn.Routing = agent.Route(turn.Question, turn.Peer, turn.Id, ct);
                        break;
                    case 553: turn.QueryConfirmed = true; break;
                    case 350:
                        turn.AcceptAudio = false; turn.TtsType = Str("tts_type");
                        if (!turn.InputEnded || turn.Routing is null || turn.Replayed && !turn.QueryConfirmed) break;
                        await Route(turn, link, ct);
                        turn.AcceptAudio = turn.Custom ? turn.TtsType == "chat_tts_text" : turn.TtsType is "default" or "network" or "audit_content_risky" or "sing";
                        break;
                    case 550:
                        if (turn.Routing is null || turn.Replayed && !turn.QueryConfirmed) break;
                        await Route(turn, link, ct);
                        if (!turn.Custom && turn.Answer.Length < 6000) { turn.Answer.Append(Str("content")); state.SetChat(turn.Id, answer: turn.Answer.ToString()); }
                        break;
                    case 352:
                        if (turn.AcceptAudio && !turn.AudioEnded) await Output(turn, message.Payload, ct);
                        break;
                    case 359:
                        if (!turn.AcceptAudio || turn.AudioEnded) break;
                        turn.AudioEnded = true;
                        if (turn.Bytes == 0) throw new IOException("豆包未返回可播放的音频。");
                        if (turn.Peer is not null) await turn.Peer.Json(new { type = "voice.audioEnd", streamId = turn.Id, sampleRate = 24000, durationMs = turn.Bytes / 48 }, ct);
                        else Played(null, turn.Id);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (connection == link && !ct.IsCancellationRequested) Fail(ex); }
    }
    private async Task Route(Turn turn, DoubaoConnection link, CancellationToken ct)
    {
        if (turn.Routed) return;
        var reply = await turn.Routing!;
        if (current != turn) throw new OperationCanceledException();
        turn.Routed = true; turn.Exit = reply.Exit; turn.Custom = reply.Text is not null;
        if (reply.Text is { } text)
        {
            turn.Answer.Clear(); turn.Answer.Append(text); state.SetChat(turn.Id, "thinking", answer: text);
            await link.Speak(text, ct);
        }
    }
    private async Task Output(Turn turn, byte[] pcm, CancellationToken ct)
    {
        if (pcm.Length % 2 != 0 || turn.Bytes + pcm.Length > 48000 * 90) throw new InvalidDataException("豆包音频格式或时长异常。");
        if (!turn.OutputStarted)
        {
            turn.OutputStarted = true; turn.FirstAudioAt = turn.Clock.ElapsedMilliseconds;
            state.SetChat(turn.Id, "speaking");
            if (turn.Peer is not null) await turn.Peer.Json(new { type = "voice.output", streamId = turn.Id }, ct);
        }
        for (var offset = 0; offset < pcm.Length; offset += 4096)
        {
            ct.ThrowIfCancellationRequested(); if (current != turn) return;
            var count = Math.Min(4096, pcm.Length - offset);
            turn.NextAudioMs = Math.Max(turn.NextAudioMs, turn.Clock.Elapsed.TotalMilliseconds) + count / 48.0;
            var wait = turn.NextAudioMs - turn.Clock.Elapsed.TotalMilliseconds - 400;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
            if (turn.Peer is not null) await turn.Peer.Send(Wire.Packet(2, turn.Id, pcm.AsSpan(offset, count)), WebSocketMessageType.Binary, ct);
            turn.Bytes += count;
        }
    }
    public void Played(SocketPeer? peer, uint id)
    {
        var turn = current;
        if (turn is null || turn.Id != id || turn.Peer != peer || !turn.AudioEnded || turn.Played) return;
        turn.Played = true; state.SetChat(turn.Id, "idle");
        agent.Completed(connection?.SessionId ?? "", turn.Question, turn.Answer.ToString(), !turn.Custom);
        Console.WriteLine($"Doubao played: bytes={turn.Bytes} firstAudioMs={Math.Max(0, turn.FirstAudioAt - turn.ReleasedAt)}");
        PlaybackFinished?.Invoke(turn.Exit);
        idle?.Cancel(); idle?.Dispose(); idle = new(); var timer = idle;
        _ = Task.Run(async () => {
            try { await Task.Delay(turn.Exit ? 1 : 20000, timer.Token); if (current == turn) Cancel(); }
            catch (OperationCanceledException) { }
        });
    }
    private async Task Duck(bool enabled)
    {
        try { using var timeout = new CancellationTokenSource(4000); await agent.Commands.Music(enabled ? "duck" : "unduck", new { }, timeout.Token); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or WebSocketException) { }
    }
    private void Fail(Exception error)
    {
        var turn = current;
        Cancel();
        if (turn is not null) state.SetChat(turn.Id, "error", error: error is IOException ? error.Message : error is OperationCanceledException ? "语音请求已取消或超时。" : "豆包语音暂时不可用，请检查网络和配置。");
    }
    public void Cancel(SocketPeer? peer = null)
    {
        var turn = current;
        if (peer is not null && turn?.Peer != peer) return;
        current = null; idle?.Cancel(); lifetime?.Cancel(); connection?.Dispose(); connection = null;
        if (turn is not null)
        {
            state.SetChat(turn.Id, "idle");
            if (turn.Peer is not null) _ = SendCancel(turn.Peer, turn.Id);
        }
        _ = Duck(false);
    }
    private static async Task SendCancel(SocketPeer peer, uint id) { try { using var timeout = new CancellationTokenSource(2000); await peer.Json(new { type = "voice.cancelled", streamId = id }, timeout.Token); } catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { } }
    public void Dispose() { if (disposed) return; disposed = true; Cancel(); idle?.Dispose(); lifetime?.Dispose(); }
}
