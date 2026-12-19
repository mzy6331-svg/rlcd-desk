using Desk.Bridge;

internal static class CatalogLiveCheck
{
    public static async Task Run(string root, string[]? modelIds = null)
    {
        var fixture = Path.Combine(root, ".local", "catalog-live-" + Guid.NewGuid().ToString("N"));
        var settings = Settings.Load(fixture);
        var credentials = Path.Combine(settings.DataDirectory, "agent.json");
        File.Copy(Path.Combine(root, ".local", "agent.json"), credentials);
        try
        {
            settings = Settings.Load(fixture);
            settings.Profile.Save(new("小豆包", true, "你叫小豆包，用一句简短中文回答。", false));
            using var memory = new AgentMemory(settings.DataDirectory);
            using var model = new ArkModel(settings.Agent);
            var state = new DeskState(settings);
            await using var router = new AgentRouter(settings, state, memory, model, new DeviceCommands(), new WindowsAudio());
            foreach (var item in AgentCatalog.Data.Models.Where(m => modelIds is null || modelIds.Contains(m.Id)))
            {
                settings.Agent.Save(new(PlanModel: item.Id, AutomaticMemory: false));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var reply = await router.Route("把开发板音量调到五十。", null, 1, timeout.Token);
                if (reply.Text != "开发板未连接，暂时无法调整音量。") throw new Exception(item.Id + " control routing failed: " + reply.Text);
                var answer = (await router.Route("七加八等于多少？", null, 2, timeout.Token)).Text ?? "";
                if (!answer.Contains("15") && !answer.Contains("十五")) throw new Exception(item.Id + " conversation failed: " + answer);
                Console.WriteLine("PASS " + item.Id + "：真实指令解析与中文对话（无硬件操作）");
            }
            foreach (var speaker in new[] { "zh_female_vv_uranus_bigtts", "zh_female_xiaohe_uranus_bigtts", "zh_male_m191_uranus_bigtts", "zh_male_taocheng_uranus_bigtts", "ICL_uranus_zh_female_keainvsheng_tob", "en_female_dacey_uranus_bigtts" })
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                var bytes = 0;
                await PlanSpeech.Speak(AgentCatalog.Preview(settings.Agent.Read(), speaker: speaker), speaker.StartsWith("en_") ? "Hello, this is a voice test." : "你好，这是音色试听。", data => { bytes += data.Length; return Task.CompletedTask; }, timeout.Token);
                if (bytes < 1000) throw new Exception("Empty voice: " + speaker);
                Console.WriteLine($"PASS {speaker}：真实音频 {bytes} bytes");
            }
        }
        finally { File.Delete(credentials); }
    }
}
