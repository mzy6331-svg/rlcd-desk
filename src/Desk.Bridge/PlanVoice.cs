using System.Diagnostics;
using System.Net.WebSockets;
using Desk.Core;

namespace Desk.Bridge;

public sealed class PlanVoice(Settings settings, DeskState state, AgentRouter agent) : IDisposable
{
    private sealed class Turn(SocketPeer? peer, uint id, int rate, CancellationToken ct, bool local)
    {
        public readonly SocketPeer? Peer = peer;
        public readonly uint Id = id;
        public readonly int Rate = rate;
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public readonly PcmResampler Resampler = new(rate);
        public PlanSpeech.Recognition? Recognition;
        public LocalSpeech.Recognition? LocalRecognition;
        public readonly bool Local = local;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public long Recorded, Bytes, ReleasedAt, FirstAudioAt;
        public double NextAudioMs;
        public bool Ended, Output, Complete, Played, Extract, Exit, Automatic, FollowUp;
        public long PlayedAt;
        public string Question = "", Answer = "";
        public string Stage = "对话";
    }
    private Turn? current;
    private readonly LocalSpeech localSpeech = new(settings);
    private readonly object gate = new();
    private readonly SemaphoreSlim duckGate = new(1);
    private readonly string session = Guid.NewGuid().ToString("N");
    private readonly ConversationHistory history = new();
    private CancellationTokenSource? idle;
    public event Action<bool>? PlaybackFinished;
    private bool IsCurrent(Turn turn) => ReferenceEquals(Volatile.Read(ref current), turn);
    private Turn Create(SocketPeer? peer, uint id, int rate, CancellationToken ct, bool automatic = false, bool continuation = false)
    {
        var previous = current;
        bool keepContext = automatic && continuation && settings.Agent.Read().ContinuousEnabled &&
            previous is { Played: true, FollowUp: true } && previous.Peer == peer && previous.Clock.ElapsedMilliseconds - previous.PlayedAt < 12000;
        Cancel(preserveContext: keepContext);
        var turn = new Turn(peer, id, rate, ct, settings.Assistant.Read().ChatMode == "local") { Automatic = automatic }; turn.Stop.CancelAfter(TimeSpan.FromMinutes(3));
        lock (gate) current = turn;
        state.Begin(id, "connecting"); _ = SetDuck(); return turn;
    }
    public async Task Begin(SocketPeer peer, uint id, int rate, CancellationToken ct, bool automatic = false, bool continuation = false)
    {
        var turn = Create(peer, id, rate, ct, automatic, continuation);
        turn.Stage = "识别";
        lock (gate) Console.WriteLine($"Agent Plan begin: automatic={automatic} continuation={continuation} contextPairs={history.Read().Length / 2}");
        try
        {
            if(turn.Local)
            {
                if(!await LocalSpeech.AsrReady(turn.Stop.Token))throw new IOException("本地语音识别未启动，请使用桌面助手快捷方式重新启动。");
                turn.LocalRecognition=localSpeech.Recognize(rate,turn.Stop.Token);
                if(!IsCurrent(turn))return;
                state.SetChat(id,"listening");await peer.Json(new {type="voice.ready",streamId=id,sampleRate=rate},turn.Stop.Token);return;
            }
            var recognition = new PlanSpeech.Recognition(text => { if (IsCurrent(turn)) state.SetChat(id, question: text); }, turn.Stop.Token);
            turn.Recognition = recognition;
            await recognition.Connect(settings.Agent.Read()); turn.Stop.Token.ThrowIfCancellationRequested();
            if (!IsCurrent(turn)) return;
            state.SetChat(id, "listening"); await peer.Json(new { type = "voice.ready", streamId = id, sampleRate = rate }, turn.Stop.Token);
        }
        catch (Exception ex) { Fail(turn, ex); }
    }
    public async Task Audio(SocketPeer peer, uint id, byte[] data)
    {
        var turn = current;
        if (turn?.Peer != peer || turn.Id != id || turn.Ended || turn.Recognition is null && turn.LocalRecognition is null) return;
        try
        {
            if (data.Length % 2 != 0 || (turn.Recorded += data.Length) > turn.Rate * 2 * 30) throw new IOException("录音超过 30 秒或格式无效。");
            if(turn.Local)await turn.LocalRecognition!.Audio(data);
            else await turn.Recognition!.Audio(turn.Resampler.Convert(data));
        }
        catch (Exception ex) { Fail(turn, ex); }
    }
    public async Task End(SocketPeer peer, uint id)
    {
        var turn = current;
        if (turn?.Peer != peer || turn.Id != id || turn.Recognition is null && turn.LocalRecognition is null || turn.Ended) return;
        turn.Ended = true; turn.ReleasedAt = turn.Clock.ElapsedMilliseconds;
        try
        {
            state.SetChat(id, "thinking"); turn.Stop.CancelAfter(TimeSpan.FromSeconds(100));
            if(turn.Local){turn.Question=await turn.LocalRecognition!.Finish();turn.LocalRecognition.Dispose();turn.LocalRecognition=null;}
            else {turn.Question = await turn.Recognition!.Finish(); turn.Recognition.Dispose(); turn.Recognition = null;}
            await Respond(turn);
        }
        catch (Exception ex) { Fail(turn, ex); }
    }
    public async Task Text(string text, SocketPeer? peer, CancellationToken ct)
    {
        var turn = Create(peer, unchecked((uint)Environment.TickCount64), 16000, ct); turn.Question = text; turn.Ended = true;
        try { await Respond(turn); } catch (Exception ex) { Fail(turn, ex); }
    }
    private async Task Respond(Turn turn)
    {
        var ct = turn.Stop.Token; ct.ThrowIfCancellationRequested(); if (!IsCurrent(turn)) return;
        if (string.IsNullOrWhiteSpace(turn.Question)) throw new IOException("没有听清，请靠近开发板再说一次。");
        state.SetChat(turn.Id, "thinking", question: turn.Question);
        turn.Stage = "对话";
        ChatMessage[] context; lock (gate) context = history.Read();
        var reply = await agent.Route(turn.Question, turn.Peer, turn.Id, ct, context);
        ct.ThrowIfCancellationRequested(); if (!IsCurrent(turn)) return;
        turn.Answer = reply.Text ?? throw new IOException("豆包没有返回回答。"); turn.Exit = reply.Exit; turn.Extract = reply.Conversation;
        state.SetChat(turn.Id, answer: turn.Answer);
        if (turn.Peer is not null)
        {
            turn.Stage = "合成";
            if(turn.Local)await localSpeech.Speak(turn.Answer,pcm=>Output(turn,pcm),ct);
            else await PlanSpeech.Speak(settings.Agent.Read(), turn.Answer, pcm => Output(turn, pcm), ct);
        }
        ct.ThrowIfCancellationRequested(); if (!IsCurrent(turn)) return;
        // Set before sending to avoid racing an immediate playback acknowledgment.
        var options = settings.Agent.Read();
        turn.FollowUp = turn.Automatic && !turn.Exit && options.WakeEnabled && options.ContinuousEnabled;
        turn.Complete = true;
        if (turn.Peer is not null) await turn.Peer.Json(new { type = "voice.audioEnd", streamId = turn.Id, sampleRate = 24000, durationMs = turn.Bytes / 48, continueListening = turn.FollowUp }, ct);
        else Played(null, turn.Id);
    }
    private async Task Output(Turn turn, byte[] pcm)
    {
        var ct = turn.Stop.Token; ct.ThrowIfCancellationRequested(); if (!IsCurrent(turn)) return;
        if (!turn.Output)
        {
            turn.Output = true; turn.FirstAudioAt = turn.Clock.ElapsedMilliseconds; state.SetChat(turn.Id, "speaking");
            await turn.Peer!.Json(new { type = "voice.output", streamId = turn.Id }, ct);
        }
        for (int offset = 0; offset < pcm.Length; offset += 4096)
        {
            ct.ThrowIfCancellationRequested(); if (!IsCurrent(turn)) return;
            int count = Math.Min(4096, pcm.Length - offset);
            turn.NextAudioMs = Math.Max(turn.NextAudioMs, turn.Clock.Elapsed.TotalMilliseconds) + count / 48.0;
            double wait = turn.NextAudioMs - turn.Clock.Elapsed.TotalMilliseconds - 400;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
            await turn.Peer!.Send(Wire.Packet(2, turn.Id, pcm.AsSpan(offset, count)), WebSocketMessageType.Binary, ct); turn.Bytes += count;
        }
    }
    public void Played(SocketPeer? peer, uint id)
    {
        var turn = current;
        if (turn is null || turn.Peer != peer || turn.Id != id || !turn.Complete || turn.Played) return;
        turn.Played = true; turn.PlayedAt = turn.Clock.ElapsedMilliseconds;
        turn.Stop.CancelAfter(Timeout.InfiniteTimeSpan); state.SetChat(id, "idle");
        lock (gate) { if (IsCurrent(turn) && !turn.Exit) history.Add(turn.Question, turn.Answer); }
        agent.Completed(session, turn.Question, turn.Answer, turn.Extract);
        Console.WriteLine($"Agent Plan played: bytes={turn.Bytes} firstAudioMs={turn.FirstAudioAt - turn.ReleasedAt}");
        PlaybackFinished?.Invoke(turn.Exit);
        idle?.Cancel(); idle?.Dispose(); idle = new(); var timer = idle;
        _ = Task.Run(async () => { try { await Task.Delay(turn.Exit ? 1 : 20000, timer.Token); if (IsCurrent(turn)) Cancel(); } catch (OperationCanceledException) { } });
    }
    private async Task SetDuck()
    {
        await duckGate.WaitAsync();
        try { using var timeout = new CancellationTokenSource(3000); await agent.Commands.Music(current is null ? "unduck" : "duck", new { }, timeout.Token); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or WebSocketException) { }
        finally { duckGate.Release(); }
    }
    private void Fail(Turn turn, Exception error)
    {
        if (!IsCurrent(turn)) return;
        var message = VoiceDiagnostics.Describe(turn.Stage, error);
        var options=settings.Agent.Read();
        if(turn.Local)options=options with {Provider="agent-plan",PlanModel="xiaodoubao-local",PlanSpeaker="Windows-Huihui"};
        VoiceDiagnostics.Record(settings.DataDirectory, turn.Stage, options, error);
        Console.Error.WriteLine($"Assistant failed: stage={turn.Stage} reason={message}");
        Cancel(); state.SetChat(turn.Id, "error", error: message);
    }
    public void Cancel(SocketPeer? peer = null, bool preserveContext = false)
    {
        Turn? turn;
        lock (gate) { turn = current; if (peer is not null && turn?.Peer != peer) return; current = null; if (!preserveContext) history.Clear(); }
        idle?.Cancel();
        if (turn is null) return;
        turn.Stop.Cancel(); turn.Recognition?.Dispose(); turn.LocalRecognition?.Dispose(); state.SetChat(turn.Id, "idle");
        if (turn.Peer is not null) _ = SendCancel(turn.Peer, turn.Id);
        _ = SetDuck();
    }
    private static async Task SendCancel(SocketPeer peer, uint id)
    {
        try { using var timeout = new CancellationTokenSource(2000); await peer.Json(new { type = "voice.cancelled", streamId = id }, timeout.Token); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
    }
    public void Dispose() { Cancel(); idle?.Dispose(); }
}
