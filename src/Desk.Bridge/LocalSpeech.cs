using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Desk.Core;

namespace Desk.Bridge;

public sealed class LocalSpeech(Settings settings)
{
    public const string Voice = "Microsoft Huihui Desktop";
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    public static async Task<bool> ModelReady(CancellationToken ct)
    {
        try {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response=await Http.GetAsync("http://127.0.0.1:1234/v1/models",timeout.Token);
            if(!response.IsSuccessStatusCode)return false;
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return json.RootElement.GetProperty("data").EnumerateArray().Any(item=>item.GetProperty("id").GetString()=="xiaodoubao-local");
        }catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or JsonException){return false;}
    }
    public static async Task<bool> AsrReady(CancellationToken ct)
    {
        try {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response=await Http.GetAsync("http://127.0.0.1:8766/health",timeout.Token);
            if(!response.IsSuccessStatusCode)return false;
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return json.RootElement.TryGetProperty("ready",out var ready)&&ready.ValueKind==JsonValueKind.True;
        }catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or JsonException){return false;}
    }
    public Recognition Recognize(int sampleRate, CancellationToken ct) => new(sampleRate,ct);
    public sealed class Recognition(int rate,CancellationToken ct):IDisposable
    {
        private readonly MemoryStream pcm=new();
        private readonly PcmResampler resampler=new(rate);
        private readonly object gate=new();
        private bool ended;
        public Task Audio(byte[] data)
        {
            ct.ThrowIfCancellationRequested();
            lock(gate){if(ended)return Task.CompletedTask;if(data.Length%2!=0||pcm.Length+data.Length*16000L/rate>960000)throw new IOException("录音超过 30 秒或格式无效。");pcm.Write(resampler.Convert(data));}
            return Task.CompletedTask;
        }
        public async Task<string> Finish()
        {
            byte[] data;lock(gate){if(ended)throw new IOException("这次录音已经结束。");ended=true;data=pcm.ToArray();}
            if(data.Length==0)return "";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var request=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:8766/transcribe");
            request.Content=new ByteArrayContent(data);request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
            try {
                using var response=await Http.SendAsync(request,timeout.Token);
                if(!response.IsSuccessStatusCode)throw new IOException($"本地语音识别返回 HTTP {(int)response.StatusCode}，请检查本地语音服务。");
                var result=await response.Content.ReadAsStringAsync(timeout.Token);
                if(result.Length>10000)throw new IOException("本地识别结果过长。");
                using var json=JsonDocument.Parse(result);return json.RootElement.GetProperty("text").GetString()??"";
            }catch(HttpRequestException){throw new IOException("本地语音识别未启动，请使用桌面助手快捷方式重新启动。");}
        }
        public void Dispose(){lock(gate){ended=true;pcm.Dispose();}}
    }
    public async Task Speak(string text,Func<byte[],Task> output,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>6000)throw new InvalidDataException("本地朗读文本为空或过长。");
        var script=Path.Combine(Directory.GetParent(settings.DataDirectory)!.FullName,"scripts","Local-Speech.ps1");
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe")) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var argument in new[]{"-NoProfile","-NonInteractive","-STA","-ExecutionPolicy","Bypass","-File",script})info.ArgumentList.Add(argument);
        using var process=Process.Start(info)??throw new IOException("无法启动本机中文朗读。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var cancel=timeout.Token.Register(()=>{try{if(!process.HasExited)process.Kill(entireProcessTree:true);}catch(InvalidOperationException){}});
        var error=process.StandardError.ReadToEndAsync(timeout.Token);
        await process.StandardInput.WriteAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).AsMemory(),timeout.Token);process.StandardInput.Close();
        using var pcm=new MemoryStream();var buffer=new byte[8192];int count;
        while((count=await process.StandardOutput.BaseStream.ReadAsync(buffer,timeout.Token))!=0){if(pcm.Length+count>4320000)throw new IOException("本地合成音频过长。");pcm.Write(buffer,0,count);}
        await process.WaitForExitAsync(timeout.Token);_ =await error;
        if(process.ExitCode!=0||pcm.Length==0||pcm.Length%2!=0)throw new IOException("本机中文朗读失败，请检查 Windows 中文语音包。");
        await output(pcm.ToArray());
    }
}
