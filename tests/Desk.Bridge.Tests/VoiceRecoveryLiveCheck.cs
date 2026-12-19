using System.Text;
using Desk.Bridge;

internal static class VoiceRecoveryLiveCheck
{
    public static async Task Run(string root)
    {
        var fixture=Path.Combine(root,".local","voice-recovery-live-"+Guid.NewGuid().ToString("N"));
        var settings=Settings.Load(fixture);
        var credential=Path.Combine(settings.DataDirectory,"agent.json");
        File.Copy(Path.Combine(root,".local","agent.json"),credential);
        try
        {
            settings=Settings.Load(fixture);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var broken=Encoding.UTF8.GetString(Encoding.GetEncoding(936).GetBytes("已继续播放网易云"));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var badBytes=0;
            try
            {
                await PlanSpeech.Speak(settings.Agent.Read(),broken,data=>{badBytes+=data.Length;return Task.CompletedTask;},timeout.Token);
                Console.WriteLine("DIAGNOSTIC 乱码输入仍返回音频："+badBytes+" bytes");
            }
            catch(IOException ex) { Console.WriteLine("REPRO 乱码音乐反馈："+ex.Message+"；audioBytes="+badBytes); }
            using var json=System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new {message=broken}));
            var repaired=AgentRouter.MusicFeedback("play",json.RootElement);
            if(repaired.Contains('\uFFFD'))throw new Exception("Damaged text was still sent to TTS.");
            var goodBytes=0;
            await PlanSpeech.Speak(settings.Agent.Read(),repaired,data=>{goodBytes+=data.Length;return Task.CompletedTask;},timeout.Token);
            if(goodBytes<1000)throw new Exception("Repaired music feedback did not return audio.");
            Console.WriteLine($"PASS 修复音乐反馈后，当前音色返回完整音频 {goodBytes} bytes");
        }
        finally {File.Delete(credential);}
    }
}
