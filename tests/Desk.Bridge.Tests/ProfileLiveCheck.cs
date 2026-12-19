using Desk.Bridge;

internal static class ProfileLiveCheck
{
    public static async Task Run(string root, bool metricsCheck = false, bool dialogCheck = false, bool voiceDialogCheck = false)
    {
        // Use a separate database and role. No user memories or recordings are sent by this check.
        var fixture = Path.Combine(root, ".local", "profile-live-" + Guid.NewGuid().ToString("N"));
        var settings = Settings.Load(fixture);
        var credentials = Path.Combine(settings.DataDirectory, "agent.json");
        File.Copy(Path.Combine(root, ".local", "agent.json"), credentials);
        try
        {
            settings = Settings.Load(fixture);
            if (!settings.Agent.Read().IsPlan) throw new InvalidOperationException("This check requires the configured Agent Plan mode.");
            using var memory = new AgentMemory(settings.DataDirectory);
            using var model = new ArkModel(settings.Agent);
            var state = new DeskState(settings);
            await using var router = new AgentRouter(settings, state, memory, model, new DeviceCommands(), new WindowsAudio());
            if (voiceDialogCheck) { await CheckVoiceDialog(settings, state, router); return; }
            if (dialogCheck) { await CheckDialog(settings, state, router); return; }
            if (metricsCheck) { await CheckMetrics(settings, state, router); return; }
            settings.Profile.Save(new("青禾", true, "你叫青禾，是一位温和的中文桌面助手。每次普通聊天以“青禾在这里。”开头，回答简短。", true));
            memory.Save(null,"个人偏好","验证用的暗号是竹叶星河。",title:"测试暗号");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var reply = await router.Route("你叫什么名字？验证用的暗号是什么？", null, 1, timeout.Token);
            if (reply.Text is null || !reply.Text.Contains("青禾") || !reply.Text.Contains("竹叶星河")) throw new Exception("Live role or memory recall did not match the fixture: " + reply.Text);
            Console.WriteLine("PASS 实际豆包回答采用角色名称与记忆暗号");
            settings.Profile.Save(settings.Profile.Read() with { MemoryEnabled=false });
            var paused = await router.Route("你叫什么名字？验证用的暗号是什么？", null, 2, timeout.Token);
            if (paused.Text is null || !paused.Text.Contains("青禾") || paused.Text.Contains("竹叶星河")) throw new Exception("Disabled memory was still recalled or role was lost: " + paused.Text);
            Console.WriteLine("PASS 暂停记忆后实际回答保留角色且不再引用暗号");
            var control = await router.Route("把开发板音量调到五十。", null, 3, timeout.Token);
            if (control.Text != "开发板未连接，暂时无法调整音量。") throw new Exception("Role interfered with volume intent routing.");
            Console.WriteLine("PASS 自定义角色仍可正确解析开发板音量指令（无硬件操作）");
        }
        finally { File.Delete(credentials); }
    }
    private static async Task CheckVoiceDialog(Settings settings, DeskState state, AgentRouter router)
    {
        settings.Profile.Save(new("小豆包",true,"你叫小豆包，简短直接回答本轮问题。",false));
        settings.Agent.Save(new(WakeEnabled:true,ContinuousEnabled:true,AutomaticMemory:false));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        using var socket = new RecordingMusicSocket(); var peer = new SocketPeer(socket);
        using var voice = new PlanVoice(settings, state, router);
        async Task Utterance(uint id, string text, bool continuation, bool expectFollowup)
        {
            using var pcm = new MemoryStream();
            await PlanSpeech.Speak(settings.Agent.Read(), text, data => { pcm.Write(data); return Task.CompletedTask; }, timeout.Token);
            await voice.Begin(peer,id,24000,timeout.Token,automatic:true,continuation:continuation);
            var bytes = pcm.ToArray();
            for (int offset=0; offset<bytes.Length; offset+=9600)
                await voice.Audio(peer,id,bytes[offset..Math.Min(offset+9600,bytes.Length)]);
            await voice.End(peer,id);
            if (state.Read().Chat.Error is { } error) throw new Exception(error);
            bool found=false;
            while(socket.Messages.Reader.TryRead(out var message))
                if(message.GetProperty("type").GetString()=="voice.audioEnd" && message.GetProperty("streamId").GetUInt32()==id)
                    found=message.GetProperty("continueListening").GetBoolean()==expectFollowup;
            if(!found || socket.AudioBytes==0) throw new Exception("Missing audio or wrong continuation signal.");
            voice.Played(peer,id);
        }
        await Utterance(100,"七加八等于多少？",false,true);
        Console.WriteLine("PASS 首次自动语音问答返回音频和继续聆听指令");
        await Utterance(101,"我刚才问的是哪两个数字相加？",true,true);
        var answer=state.Read().Chat.Answer;
        if (!(answer.Contains('七')||answer.Contains('7')) || !(answer.Contains('八')||answer.Contains('8'))) throw new Exception("Follow-up lost spoken context: "+answer);
        Console.WriteLine("PASS 连续语音识别、上下文、回答合成和播放确认完整串联");
        await Utterance(102,"结束对话。",true,false);
        Console.WriteLine("PASS 语音结束指令不再要求继续聆听");
    }
    private static async Task CheckDialog(Settings settings, DeskState state, AgentRouter router)
    {
        settings.Profile.Save(new("小豆包",true,"你叫小豆包，简短直接回答本轮问题。",false));
        var history = new ConversationHistory();
        history.Add("本次聊天的临时代号是蓝鲸七号，只用于这轮聊天。", "这轮代号是蓝鲸七号。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var followup = (await router.Route("我们刚才说的临时代号是什么？",null,1,timeout.Token,history.Read())).Text ?? "";
        if (!followup.Contains("蓝鲸七号")) throw new Exception("Follow-up lost conversation context: " + followup);
        Console.WriteLine("PASS 实际豆包能在追问中引用上一轮话题");
        history.Clear();
        var fresh = (await router.Route("我们刚才说的临时代号是什么？",null,2,timeout.Token,history.Read())).Text ?? "";
        if (fresh.Contains("蓝鲸七号")) throw new Exception("Fresh conversation retained old context.");
        Console.WriteLine("PASS 清空短期对话后不再携带上一轮代号");
        history.Add("CPU占用多少？", "CPU占用12%，温度53摄氏度。");
        state.SetMetrics(new(87,65,0,0,"测试显卡",91,null,null));
        var latest = (await router.Route("现在它的占用和温度呢？",null,3,timeout.Token,history.Read())).Text ?? "";
        if (!latest.Contains("87") || latest.Contains("53")) throw new Exception("Historical metrics overrode current readings: " + latest);
        Console.WriteLine("PASS 追问指代 CPU 时使用当前读数，不重复旧温度");
        var exit = await router.Route("结束对话。",null,4,timeout.Token,history.Read());
        if (!exit.Exit) throw new Exception("Exit was not recognized.");
        Console.WriteLine("PASS 结束对话直接退出");
    }
    private static async Task CheckMetrics(Settings settings, DeskState state, AgentRouter router)
    {
        settings.Profile.Save(new("小豆包",true,"你叫小豆包，是运哥的桌面助手，风趣幽默，帮助管理音乐、监控电脑状态。回答直接自然。",true));
        state.SetMetrics(new(12,56,0,0,"测试显卡",34,53,44));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var combined = (await router.Route("小豆包介绍一下自己，再告诉我电脑现在忙不忙？",null,1,timeout.Token)).Text ?? "";
        Console.WriteLine("组合问题回答：" + combined);
        if (!combined.Contains("小豆包") || !combined.Contains("12") || !combined.Contains("忙") || combined.Contains("稍等")) throw new Exception("Combined introduction and metrics query was not fully answered.");
        Console.WriteLine("PASS 介绍角色并用当前占用率回答忙不忙，不再让用户等待后续查询");
        state.SetMetrics(new(87,65,0,0,"测试显卡",91,null,null));
        var current = (await router.Route("电脑现在忙不忙？CPU温度多少？",null,2,timeout.Token)).Text ?? "";
        Console.WriteLine("更新读数回答：" + current);
        if (!current.Contains("87") || current.Contains("53") || !(current.Contains("未") || current.Contains("无法") || current.Contains("没有"))) throw new Exception("Latest metrics or unavailable temperature was not respected.");
        Console.WriteLine("PASS 使用本轮新读数，温度缺失时不编造");
        var negative = (await router.Route("小豆包，只介绍你自己，先不要报告电脑状态或占用率。",null,3,timeout.Token)).Text ?? "";
        if (!negative.Contains("小豆包") || negative.Contains("87") || negative.Contains("91") || negative.Contains("65%")) throw new Exception("Negated metrics request still reported readings.");
        Console.WriteLine("PASS 否定状态查询时不夹带电脑读数");
    }
}
