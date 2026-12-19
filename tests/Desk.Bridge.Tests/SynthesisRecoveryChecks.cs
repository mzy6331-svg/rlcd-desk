using System.Net;
using System.Text;
using Desk.Bridge;

internal static class SynthesisRecoveryChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var directory=Path.Combine(Directory.GetCurrentDirectory(),".local","synthesis-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);var config=new AgentConfiguration(directory);config.Save(new(PlanKey:"fixture-speech-secret"));
        var retry=new SpeechHandler(HttpStatusCode.GatewayTimeout,HttpStatusCode.OK);var bytes=0;
        await PlanSpeech.Speak(config.Read(),"正常反馈",data=>{bytes+=data.Length;return Task.CompletedTask;},CancellationToken.None,retry);
        check(retry.Calls==2 && bytes==4,"合成服务504且未输出音频时仅重试一次，最终音频只播放一份");
        var invalid=new SpeechHandler(HttpStatusCode.BadRequest,HttpStatusCode.OK);
        try { await PlanSpeech.Speak(config.Read(),"正常反馈",_=>Task.CompletedTask,CancellationToken.None,invalid);throw new Exception("Expected HTTP400"); }
        catch(IOException ex) {check(invalid.Calls==1 && ex.Message.Contains("HTTP 400") && !ex.Message.Contains("fixture-speech-secret"),"合成参数400不盲目重试，错误阶段和原因脱敏保留");}
        var unavailable=new SpeechHandler(HttpStatusCode.ServiceUnavailable,HttpStatusCode.GatewayTimeout,HttpStatusCode.OK);
        try {await PlanSpeech.Speak(config.Read(),"正常反馈",_=>Task.CompletedTask,CancellationToken.None,unavailable);throw new Exception("Expected service failure");}
        catch(IOException ex){check(unavailable.Calls==2 && ex.Data["Provider.HttpStatus"] is 504,"连续合成故障最多两次请求，不无限重试");}
        var partial=new SpeechHandler(HttpStatusCode.OK,HttpStatusCode.OK);var partialBytes=0;
        try
        {
            await PlanSpeech.Speak(config.Read(),"正常反馈",data=>{
                partialBytes+=data.Length;throw ProviderFailure.Create("合成",504,"");
            },CancellationToken.None,partial);
            throw new Exception("Expected partial output failure");
        }
        catch(IOException){check(partial.Calls==1 && partialBytes==4,"已有音频输出后不重试，避免重复朗读");}
    }
    private sealed class SpeechHandler(params HttpStatusCode[] statuses):HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(request.RequestUri!.AbsoluteUri!=PlanSpeech.TtsUrl || request.Headers.GetValues("X-Api-Key").Single()!="fixture-speech-secret")throw new Exception("Unexpected speech request");
            var status=statuses[Math.Min(Calls++,statuses.Length-1)];
            var body=status==HttpStatusCode.OK?"{\"code\":0,\"data\":\"AQACAA==\"}\n{\"code\":20000000}\n":
                "{\"error\":{\"code\":\"GatewayFailure\",\"message\":\"fixture-speech-secret\"}}";
            return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(body,Encoding.UTF8,"application/json")});
        }
    }
}
