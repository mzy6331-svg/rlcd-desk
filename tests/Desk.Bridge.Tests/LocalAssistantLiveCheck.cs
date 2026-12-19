using Desk.Bridge;
using System.Text.Json;

internal static class LocalAssistantLiveCheck
{
    public static async Task Run(string root)
    {
        var fixture=Path.Combine(root,".local","local-live-"+Guid.NewGuid().ToString("N"));
        var settings=Settings.Load(fixture);settings.Assistant.Save(new(ChatMode:"local"));
        settings.Agent.Save(new(WakeEnabled:true,ContinuousEnabled:true,AutomaticMemory:false));
        Directory.CreateDirectory(Path.Combine(fixture,"scripts"));
        File.Copy(Path.Combine(root,"scripts","Local-Speech.ps1"),Path.Combine(fixture,"scripts","Local-Speech.ps1"));
        settings.Profile.Save(new("小豆包",true,"你叫小豆包，称呼用户运哥，回答简短风趣，直接回答本轮问题。",true));
        using var memory=new AgentMemory(settings.DataDirectory);memory.Save(null,"称呼","用户称呼是运哥。",title:"称呼");
        using var model=new ArkModel(settings.Agent,settings.Assistant);
        var state=new DeskState(settings);state.SetMetrics(new(12,44,0,0,"测试显卡",4,55,38));
        await using var router=new AgentRouter(settings,state,memory,model,new DeviceCommands(),new WindowsAudio());
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var hello=(await router.Route("你叫什么名字？应该怎么称呼我？",null,1,timeout.Token)).Text??"";
        if(!hello.Contains("小豆包")||!hello.Contains("运哥"))throw new Exception("Local role/memory failed: "+hello);
        Console.WriteLine("PASS 本地模型无云密钥，读取角色与记忆："+hello);
        var metrics=(await router.Route("电脑现在忙不忙？CPU温度多少？",null,2,timeout.Token)).Text??"";
        if(!metrics.Contains("12")||!metrics.Contains("55"))throw new Exception("Local live facts failed: "+metrics);
        Console.WriteLine("PASS 本地模型读取本轮电脑状态："+metrics);
        var volume=(await router.Route("把开发板音量调到五十。",null,3,timeout.Token)).Text;
        if(volume!="开发板未连接，暂时无法调整音量。")throw new Exception("Local volume routing failed: "+volume);
        Console.WriteLine("PASS 本地音量意图正确（隔离测试无硬件操作）");
        using var socket=new RecordingMusicSocket();var peer=new SocketPeer(socket);
        using var voice=new PlanVoice(settings,state,router);
        using var speech=new MemoryStream();
        await new LocalSpeech(settings).Speak("七加八等于几？",data=>{speech.Write(data);return Task.CompletedTask;},timeout.Token);
        await voice.Begin(peer,100,24000,timeout.Token,automatic:true);
        var pcm=speech.ToArray();
        for(var offset=0;offset<pcm.Length;offset+=9600)await voice.Audio(peer,100,pcm[offset..Math.Min(offset+9600,pcm.Length)]);
        await voice.End(peer,100);
        var chat=state.Read().Chat;
        if(chat.Error is not null)throw new Exception(chat.Error);
        if(!chat.Answer.Contains("15")&&!chat.Answer.Contains("十五"))throw new Exception("Local spoken math failed: "+chat.Question+" => "+chat.Answer);
        var follows=false;
        while(socket.Messages.Reader.TryRead(out var message))
            if(message.GetProperty("type").GetString()=="voice.audioEnd")follows=message.GetProperty("continueListening").GetBoolean();
        if(!follows||socket.AudioBytes==0)throw new Exception("Local audio missing continuation flag.");
        voice.Played(peer,100);
        Console.WriteLine("PASS 完全本地合成提问 → 识别 → 模型 → 合成回答与继续聆听："+chat.Question+" => "+chat.Answer);
    }
}
