namespace Desk.Bridge;

// OpenAI-compatible transcription uploads a completed WAV. PCM stays in bounded
// memory until release; no recording files or provider credentials go to USB.
public sealed class CloudSpeech(Settings settings, CompatibleApi api)
{
    public Task<Recognition> Recognize(Action<string> partial, CancellationToken ct, int sampleRate = 16000)
    {
        ct.ThrowIfCancellationRequested();
        if (!settings.SpeechConfigured) throw new InvalidOperationException("尚未配置语音接口。请在电脑网页的“语音助手配置”中保存接口设置。");
        if (sampleRate is not (16000 or 24000)) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        return Task.FromResult(new Recognition(api, settings.Assistant.Read(), sampleRate, partial, ct));
    }
    public Task Speak(string text, Func<byte[], Task> audio, CancellationToken ct) => api.Speak(settings.Assistant.Read(), text, audio, ct);
    public sealed class Recognition(CompatibleApi api, AssistantOptions options, int rate, Action<string> partial, CancellationToken ct) : IDisposable
    {
        private readonly MemoryStream buffer = new();
        private readonly object gate = new();
        private bool finished;
        public Task Send(byte[] pcm)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate) {
                if (finished) return Task.CompletedTask;
                if (pcm.Length % 2 != 0 || buffer.Length + pcm.Length > rate * 2 * 30) throw new IOException("录音超过 30 秒或 PCM 格式无效。");
                buffer.Write(pcm);
            }
            return Task.CompletedTask;
        }
        public async Task<string> Finish()
        {
            byte[] pcm;
            lock (gate) { if (finished) throw new IOException("这次录音已经结束。"); finished = true; pcm = buffer.ToArray(); }
            if (pcm.Length == 0) return "";
            var text = await api.Transcribe(options, pcm, rate, ct); partial(text); return text;
        }
        public void Dispose() { lock (gate) { finished = true; buffer.Dispose(); } }
    }
}
