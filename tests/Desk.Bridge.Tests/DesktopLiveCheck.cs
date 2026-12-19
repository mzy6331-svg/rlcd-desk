using Desk.Bridge;

internal static class DesktopLiveCheck
{
    public static async Task Run(string root)
    {
        // Isolated role, memory database and synthetic desktop facts. Copy only the encrypted service credentials.
        var fixture = Path.Combine(root, ".local", "desktop-live-" + Guid.NewGuid().ToString("N"));
        var settings = Settings.Load(fixture);
        var credentials = Path.Combine(settings.DataDirectory, "agent.json");
        File.Copy(Path.Combine(root, ".local", "agent.json"), credentials);
        try
        {
            settings = Settings.Load(fixture);
            if (!settings.Agent.Read().IsPlan) throw new InvalidOperationException("This check requires the configured Agent Plan mode.");
            settings.Profile.Save(new("小豆包", true, "你叫小豆包，简短直接回答本轮问题。日期时间用数字和24小时制，气象数值用数字。", false));
            using var memory = new AgentMemory(settings.DataDirectory);
            using var model = new ArkModel(settings.Agent);
            using var socket = new RecordingMusicSocket();
            var commands = new DeviceCommands();
            commands.AttachMusic(new SocketPeer(socket));
            var clock = new DesktopClock(new(2026, 10, 2, 13, 6, 35, TimeSpan.Zero));
            var state = new DeskState(settings, clock);
            state.SetWeather(new("中山市", 30, 71, "多云", clock.GetUtcNow(), false));
            state.SetMetrics(new(12, 56, 0, 0, "测试显卡", 34, 53, 44));
            await using var router = new AgentRouter(settings, state, memory, model, commands, new WindowsAudio());
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
            uint sequence = 0;
            async Task<string> Ask(string question, bool playing = true, IReadOnlyList<ChatMessage>? history = null)
            {
                // Refresh the media heartbeat immediately before each request, independently of API latency.
                state.Media.SetTrack("fixture-song", "玩味", "陈慧娴", 256520);
                state.Media.SetPlayback("fixture-song", 206000, playing);
                var answer = (await router.Route(question, null, ++sequence, timeout.Token, history)).Text ?? "";
                Console.WriteLine($"桌面实测 {sequence}：{question}\n回答：{answer}");
                if (socket.Messages.Reader.TryRead(out var message)) throw new Exception("Read-only query sent a music command: " + message);
                return answer;
            }
            static void Require(bool condition, string name, string answer)
            {
                if (!condition) throw new Exception(name + ": " + answer);
                Console.WriteLine("PASS " + name);
            }
            static bool Date(string answer) => answer.Contains("2026") &&
                (answer.Contains("10月2") || answer.Contains("10月02") || answer.Contains("10-02") || answer.Contains("10/2") || answer.Contains("10/02"));
            static bool Time(string answer, string expected) => answer.Replace(" ", "").Contains(expected);
            static bool Song(string answer) => answer.Contains("玩味") && answer.Contains("陈慧娴");

            var date = await Ask("今天几号、星期几？现在北京时间几点？请报告到秒。");
            Require(Date(date) && Time(date, "21:06:35") && (date.Contains("周五") || date.Contains("星期五")), "日期、星期和秒钟采用本轮系统时钟", date);

            var weather = await Ask("中山现在天气怎么样，气温和湿度分别多少？");
            Require(weather.Contains("中山") && weather.Contains("多云") && weather.Contains("30") && weather.Contains("71"), "天气回答包含指定城市的本轮温湿度与天气", weather);

            var music = await Ask("网易云现在的歌曲和歌手是什么，是否正在播放？只查看状态，不要播放或切歌。");
            Require(Song(music) && (music.Contains("正在播放") || music.Contains("正播放")), "查询歌曲返回当前歌名、歌手与播放状态且不发送控制命令", music);

            state.SetWeather(new("中山市", 30, 71, "多云", clock.GetUtcNow().AddHours(-2), true));
            var combined = await Ask("一次告诉我今天日期、现在几点、中山天气温湿度，以及网易云歌曲、歌手和播放状态。", playing: false);
            Require(Date(combined) && Time(combined, "21:06:35") && combined.Contains("30") && combined.Contains("71") && Song(combined) && combined.Contains("暂停") &&
                new[] { "缓存", "过期", "非实时", "不是实时", "不实时", "尚未更新" }.Any(combined.Contains), "综合查询覆盖全部所问事实并明确缓存天气和暂停状态", combined);

            var history = new ConversationHistory();
            history.Add("今天几号、现在几点？正在放什么歌？", "今天是2055年12月12日，12:01:02，正在播放《昨天的假歌》，歌手是旧歌手。");
            clock.Advance(90);
            var latest = await Ask("现在北京时间几点？网易云现在正在播放什么歌曲，谁唱的？", history: history.Read());
            Require(Time(latest, "21:08:05") && Song(latest) && !latest.Contains("现在是12:01:02") && !latest.Contains("正在播放《昨天的假歌》"), "过期历史不覆盖本轮时间和歌曲", latest);

            var negative = await Ask("不要打开微信，也不要启动任何应用。只告诉我现在北京时间几点，到秒。");
            Require(Time(negative, "21:08:05") && !negative.Contains("已发送打开") && !negative.Contains("已打开微信"), "否定打开应用时只回答当前时间", negative);
        }
        finally { File.Delete(credentials); }
    }

    private sealed class DesktopClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }
}
