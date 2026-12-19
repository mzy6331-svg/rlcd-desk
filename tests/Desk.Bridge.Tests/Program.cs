using System.Buffers.Binary;
using Desk.Core;
using Desk.Bridge;

if (args.Contains("--live-profile")) { await ProfileLiveCheck.Run(Directory.GetCurrentDirectory()); return; }
if (args.Contains("--live-metrics")) { await ProfileLiveCheck.Run(Directory.GetCurrentDirectory(), true); return; }
if (args.Contains("--live-dialog")) { await ProfileLiveCheck.Run(Directory.GetCurrentDirectory(), dialogCheck: true); return; }
if (args.Contains("--live-voice-dialog")) { await ProfileLiveCheck.Run(Directory.GetCurrentDirectory(), voiceDialogCheck: true); return; }
if (args.Contains("--live-catalog")) { await CatalogLiveCheck.Run(Directory.GetCurrentDirectory(), args.Length>1?args[1..]:null); return; }
if (args.Contains("--live-desktop")) { await DesktopLiveCheck.Run(Directory.GetCurrentDirectory()); return; }
if (args.Contains("--live-search")) { await SearchLiveCheck.Run(Directory.GetCurrentDirectory()); return; }
if (args.Contains("--live-voice-recovery")) { await VoiceRecoveryLiveCheck.Run(Directory.GetCurrentDirectory()); return; }
if (args.Contains("--live-local")) { await LocalAssistantLiveCheck.Run(Directory.GetCurrentDirectory()); return; }
var passed = 0;
void Check(bool value, string name) { if (!value) throw new Exception("FAIL " + name); Console.WriteLine("PASS " + name); passed++; }
void Reject(Action action, string name) { try { action(); } catch (InvalidDataException) { Check(true, name); return; } throw new Exception("FAIL " + name); }
WindowsApplicationsChecks.Run(Check,Reject);
DesktopContextChecks.Run(Check);
BrowserSearchChecks.Run(Check,Reject);
StockQuoteChecks.Run(Check,Reject);
await WebSearchChecks.Run(Check,Reject);
ProviderFailureChecks.Run(Check);
VoiceDiagnosticsChecks.Run(Check);
await SynthesisRecoveryChecks.Run(Check);
await LocalModelChecks.Run(Check);
using(var brokenFeedback=System.Text.Json.JsonDocument.Parse("{\"message\":\"�Ѽ�������������\"}"))
{
    Check(AgentRouter.MusicFeedback("play",brokenFeedback.RootElement)=="已继续播放网易云音乐。","音乐成功反馈乱码时使用确认过的操作生成可合成中文");
    Check(AgentRouter.MusicFeedback("searchPlay",brokenFeedback.RootElement)=="已在网易云播放找到的歌曲。","点歌反馈乱码不编造歌名也不把乱码传给语音服务");
}
using(var normalFeedback=System.Text.Json.JsonDocument.Parse("{\"message\":\"已播放蔡琴的渡口\"}"))
    Check(AgentRouter.MusicFeedback("searchPlay",normalFeedback.RootElement)=="已播放蔡琴的渡口","正常中文歌曲反馈保持原样");
var dialog = new ConversationHistory();
dialog.Add(" ", "回答"); Check(dialog.Read().Length == 0, "空对话不进入短期上下文");
for (int i=0; i<8; ++i) dialog.Add("问题"+i, "回答"+i);
var dialogSnapshot = dialog.Read();
Check(dialogSnapshot.Length==12 && dialogSnapshot[0].Content=="问题2" && dialogSnapshot[^1].Content=="回答7" && dialogSnapshot[0].Role=="user" && dialogSnapshot[1].Role=="assistant", "只保留最近六轮完整问答和角色顺序");
dialog.Clear(); Check(dialog.Read().Length==0 && dialogSnapshot.Length==12, "退出清除短期上下文且不改动已经发出的快照");
dialog.Add(new string('问',1500),new string('答',2500));
Check(dialog.Read()[0].Content.Length==1200 && dialog.Read()[1].Content.Length==2000, "限制单轮上下文长度");
Check(AgentRouter.IsExitRequest("结束对话。") && AgentRouter.IsExitRequest("再见！") && !AgentRouter.IsExitRequest("不要结束对话") && !AgentRouter.IsExitRequest("如何退出聊天？"), "只对明确结束指令退出，不误判否定和询问");
Check(ChineseDate.Label(new(2026,9,25,12,0,0,TimeSpan.FromHours(8))).Contains("中秋节"), "2026 中秋节");
Check(ChineseDate.Label(new(2026,9,24,16,0,0,TimeSpan.Zero)).Contains("9月25日"), "北京时间跨天");
Check(ChineseDate.Label(new(2026,2,16,12,0,0,TimeSpan.FromHours(8))).Contains("除夕"), "除夕计算");
Check(ChineseDate.Label(new(2025,7,25,12,0,0,TimeSpan.FromHours(8))).Contains("闰六月"), "闰月不误报节日");
var temperatureNow = DateTimeOffset.UtcNow;
string TemperatureJson(double? value, DateTimeOffset time, int parent = 123, string status = "ready") => System.Text.Json.JsonSerializer.Serialize(new { cpu = value, sensor = "CPU (Tctl/Tdie)", at = time, parentId = parent, status });
Check(TemperatureService.ParseCpu(TemperatureJson(55.5, temperatureNow), temperatureNow, 123) == (55.5, "CPU (Tctl/Tdie)"), "CPU 温度保留真实传感器读数和名称");
Check(TemperatureService.ParseCpu(TemperatureJson(55, temperatureNow.AddSeconds(-16)), temperatureNow, 123).Cpu is null && TemperatureService.ParseCpu(TemperatureJson(55, temperatureNow, 456), temperatureNow, 123).Cpu is null, "丢弃过期及上次助手进程的温度");
Check(TemperatureService.ParseCpu(TemperatureJson(0, temperatureNow), temperatureNow, 123).Cpu is null && TemperatureService.ParseCpu(TemperatureJson(131, temperatureNow), temperatureNow, 123).Cpu is null, "无效温度不会显示为零度或越界值");
Check(TemperatureService.ParseCpu(TemperatureJson(null, temperatureNow, status: "admin_required"), temperatureNow, 123).Status.Contains("管理员"), "缺少温度权限时提供明确状态");
Reject(()=>new WindowsAudio().Set(volume:101), "电脑音量拒绝越界输入");
Reject(()=>new WindowsAudio().Set(volume:50,step:10), "电脑音量拒绝冲突操作");
var knownMetrics=AgentRouter.MetricsSummary(new(12,56,0,0,"测试显卡",34,53,44));
Check(knownMetrics.Contains("CPU 占用 12%") && knownMetrics.Contains("GPU 占用 34%") && knownMetrics.Contains("内存占用 56%") && knownMetrics.Contains("53摄氏度"),"组合查询使用明确的占用率和温度事实");
var unknownMetrics=AgentRouter.MetricsSummary(new(null,null,0,0,"测试显卡",double.NaN));
Check(unknownMetrics.Contains("CPU 占用 暂未获取") && unknownMetrics.Contains("CPU 温度 暂未获取") && unknownMetrics.Contains("GPU 占用 暂未获取") && !unknownMetrics.Contains("0%"),"缺失和无效监控读数不变成零或空白百分号");
var encoded = DoubaoProtocol.Encode(100,"session",DoubaoProtocol.Json(new { ok=true })); encoded[1]=0x94;
var decoded = DoubaoProtocol.Decode(encoded);
Check(decoded.Event==100 && decoded.SessionId=="session", "豆包会话帧解析");
using (var musicSocket = new RecordingMusicSocket())
using (var cancelSearch = new CancellationTokenSource())
{
    var commands = new DeviceCommands(); var peer = new SocketPeer(musicSocket); commands.AttachMusic(peer);
    var pendingSearch = commands.Music("searchPlay", new { artist = "蔡琴" }, cancelSearch.Token);
    var sent = await musicSocket.Messages.Reader.ReadAsync();
    cancelSearch.Cancel();
    try { await pendingSearch; throw new Exception("cancelled search must fail"); }
    catch (OperationCanceledException) { }
    var cancelled = await musicSocket.Messages.Reader.ReadAsync();
    Check(cancelled.GetProperty("type").GetString() == "command.cancel" && cancelled.GetProperty("requestId").GetString() == sent.GetProperty("requestId").GetString(), "取消点歌通知插件终止对应搜索");
    using var stale = System.Text.Json.JsonDocument.Parse("{\"requestId\":\"" + sent.GetProperty("requestId").GetString() + "\",\"ok\":true}");
    commands.Result(peer, stale.RootElement);
    var next = commands.Music("searchPlay", new { query = "渡口" }, CancellationToken.None);
    var second = await musicSocket.Messages.Reader.ReadAsync();
    Check(!next.IsCompleted && second.GetProperty("requestId").GetString() != sent.GetProperty("requestId").GetString(), "迟到回复不能完成后续点歌请求");
    using var reply = System.Text.Json.JsonDocument.Parse("{\"requestId\":\"" + second.GetProperty("requestId").GetString() + "\",\"ok\":true,\"message\":\"已播放\"}");
    commands.Result(peer, reply.RootElement); await next;
    Check(!musicSocket.Messages.Reader.TryRead(out _), "已完成的点歌不发送取消指令");
}
Reject(()=>DoubaoProtocol.Decode(encoded[..^1]),"拒绝截断的豆包帧");
var corrupt=encoded.ToArray();BinaryPrimitives.WriteInt32BigEndian(corrupt.AsSpan(8,4),int.MaxValue);
Reject(()=>DoubaoProtocol.Decode(corrupt),"拒绝越界的会话标识长度");
var converter = new PcmResampler(24000); using var audio = new MemoryStream();
for(var chunk=0;chunk<50;chunk++) { var data=new byte[960];for(var i=0;i<480;i++)BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i*2,2),(short)(10000*Math.Sin(2*Math.PI*1000*(chunk*480+i)/24000)));audio.Write(converter.Convert(data)); }
Check(audio.Length==32000,"流式重采样一秒恰好 16000 帧");
var samples=audio.ToArray();double error=0, energy=0;for(var i=100;i<16000;i++){var sample=BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(i*2,2));var expected=10000*Math.Sin(2*Math.PI*1000*(i/16000.0-12/24000.0));error+=(sample-expected)*(sample-expected);energy+=expected*expected;}
Check(error/energy<.01,"重采样保持 1kHz 波形和幅度");
var root=Directory.GetCurrentDirectory();
var fixture=Path.Combine(root,".local","memory-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
var config = new AgentConfiguration(fixture);
Check(config.Read().ModelId == "doubao-seed-2.0-mini" && config.Read().IsPlan && !config.Read().Configured, "Small 套餐默认模型及未配置状态");
config.Save(new(PlanKey:"test-plan-secret", Token:"test-old-token", ApiKey:"test-old-key"));
config.Save(new(PlanModel:"doubao-seed-2.1-lite", ContinuousEnabled:true));
var saved = new AgentConfiguration(fixture).Read();
Check(saved.Configured && AgentConfiguration.Unprotect(saved.ProtectedPlanKey)=="test-plan-secret" && AgentConfiguration.Unprotect(saved.ProtectedApiKey)=="test-old-key", "套餐密钥加密持久化且不覆盖原服务凭据");
Check(!File.ReadAllText(Path.Combine(fixture,"agent.json")).Contains("test-plan-secret"), "配置文件不保存明文密钥");
Check(saved.ContinuousEnabled && System.Text.Json.JsonSerializer.Serialize(config.View()).Contains("\"ContinuousEnabled\":true"), "连续对话开关跨重启保留并在配置接口返回");
Reject(()=>config.Save(new(Provider:"unknown")), "拒绝未知套餐连接类型");
Reject(()=>config.Save(new(PlanModel:null!)), "空模型返回可理解校验错误");
Check(AgentCatalog.Data.Models.Select(m=>m.Id).Distinct().Count()==12 && AgentCatalog.Data.Voices.Select(v=>v.Id).Distinct().Count()==431, "模型与音色清单成功加载并去重");
Reject(()=>config.Save(new(PlanModel:"kimi-k3")), "Small 套餐拒绝更高档专用模型");
Reject(()=>config.Save(new(PlanModel:"doubao-seed-2.0-lite")), "新选项排除即将下线的对话模型");
Reject(()=>config.Save(new(PlanSpeaker:"zh_female_cancan_mars_bigtts")), "拒绝混用语音 1.0 音色");
var beforePreview = File.ReadAllText(Path.Combine(fixture,"agent.json"));
var previewOptions = AgentCatalog.Preview(config.Read(), model:"deepseek-v4-flash", speaker:"zh_female_xiaohe_uranus_bigtts");
Check(previewOptions.PlanModel=="deepseek-v4-flash" && previewOptions.PlanSpeaker=="zh_female_xiaohe_uranus_bigtts" && previewOptions.ProtectedPlanKey==config.Read().ProtectedPlanKey && File.ReadAllText(Path.Combine(fixture,"agent.json"))==beforePreview,"试用模型和音色沿用密钥但不保存配置");
config.Save(new(PlanModel:previewOptions.PlanModel,PlanSpeaker:previewOptions.PlanSpeaker,WakeEnabled:true,ContinuousEnabled:true));
var selectedOptions=new AgentConfiguration(fixture).Read();
Check(selectedOptions.PlanModel==previewOptions.PlanModel && selectedOptions.PlanSpeaker==previewOptions.PlanSpeaker && selectedOptions.WakeEnabled && selectedOptions.ContinuousEnabled && selectedOptions.ProtectedPlanKey==saved.ProtectedPlanKey,"新模型和音色跨重启持久化并保留密钥与交互选项");
AgentCatalog.ValidateVoice("existing_custom_voice", "existing_custom_voice");
Reject(()=>AgentCatalog.Preview(config.Read(),speaker:"unknown_voice"),"试听拒绝未知音色");
Check(AgentCatalog.Model("glm-5.3-flash")!.AlwaysThinks && AgentCatalog.Model("kimi-k2.7-code")!.AlwaysThinks && !AgentCatalog.Model("doubao-seed-2.0-mini")!.AlwaysThinks,"按实测区别模型的思考参数");
var originalAgentFile = File.ReadAllText(Path.Combine(fixture,"agent.json"));
var profile = new AgentProfile(fixture);
Check(profile.Read() == new AgentProfileOptions(), "旧安装默认开启记忆且不强加自定义角色");
profile.Save(new("星星",true,"你是星星，一位爱讲笑话的中文助手。\n用简短的句子回答。",true));
Check(new AgentProfile(fixture).Read()==profile.Read(),"角色名称和多段介绍跨重启保留");
Check(AgentProfile.Instructions(profile.Read()).Contains("星星") && AgentProfile.Instructions(profile.Read()).Contains("爱讲笑话"),"中文角色以原文传给模型，避免转义码误读名字");
profile.Save(profile.Read() with { CustomRole=false, MemoryEnabled=false });
Check(profile.Read().Introduction.Contains("爱讲笑话") && !AgentProfile.Instructions(profile.Read()).Contains("爱讲笑话"),"关闭自定义保留介绍但不传给模型");
Check(File.ReadAllText(Path.Combine(fixture,"agent.json"))==originalAgentFile,"角色保存不改动接口凭据和音色");
Reject(()=>profile.Save(new(" ")),"拒绝空角色名称");
Reject(()=>profile.Save(new("星星",true," ")),"拒绝开启自定义却没有介绍");
Reject(()=>profile.Save(new("星星",true,new string('好',4001))),"限制过长角色介绍");
Check(new AgentProfile(fixture).Read()==profile.Read(),"校验失败不覆盖已保存角色");
var legacy=Path.Combine(fixture,"legacy");Directory.CreateDirectory(legacy);
using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+Path.Combine(legacy,"memory.db"))) {
    db.Open(); using var cmd=db.CreateCommand();
    cmd.CommandText="CREATE TABLE memories(id INTEGER PRIMARY KEY,category TEXT NOT NULL,text TEXT NOT NULL,keywords TEXT NOT NULL,manual INTEGER NOT NULL,updated TEXT NOT NULL); INSERT INTO memories VALUES(42,'音乐偏好','我喜欢粤语歌','粤语',1,'2026-09-25T00:00:00Z')";cmd.ExecuteNonQuery();
}
using(var migrated=new AgentMemory(legacy)) {
    var item=migrated.List().Single();Check(item.Id==42 && item.Text=="我喜欢粤语歌" && item.Title=="" && item.Manual,"旧数据库升级保留条目和手动标记");
    migrated.Save(item.Id,item.Category,item.Text,item.Keywords,title:"音乐喜好");
    Check(migrated.List().Single().Title=="音乐喜好" && migrated.Recall("粤语").Contains("音乐喜好"),"命名记忆可编辑并参与召回");
    migrated.Save(item.Id,item.Category,"我喜欢粤语老歌");
    Check(migrated.List().Single().Title=="音乐喜好","语音更正记忆不丢失条目名称");
    var before=migrated.Revision;migrated.InvalidatePending();
    Check(migrated.Save(null,"持续话题","待处理的旧对话",manual:false,expectedRevision:before)==0,"修改角色开关后阻止旧任务重新写入记忆");
    Reject(()=>migrated.Save(item.Id,item.Category,item.Text,title:new string('好',81)),"拒绝过长记忆条目名称");
}
var profileSettings=Settings.Load(Path.Combine(fixture,"router"));
var screenClock = new FakeTime(); var screenState = new DeskState(profileSettings, screenClock);
screenState.Media.SetTrack("recovery", "恢复歌词测试", "测试歌手", 60000);
screenState.Media.SetLyrics("recovery", "[00:00]第一句\n[00:03]第二句");
screenState.Media.SetPlayback("recovery", 3500, false);
screenState.Begin(201,"listening"); screenState.SetChat(201,"error",error:"没有听清，请靠近开发板再说一次。");
screenClock.Advance(4999); var beforeRecovery=screenState.Read();
Check(beforeRecovery.Chat.Phase=="error" && beforeRecovery.Chat.Error!.Contains("没有听清"), "识别失败提示保留五秒供阅读");
screenClock.Advance(1); var recovered=screenState.Read();
Check(recovered.Chat.Phase=="idle" && recovered.Chat.Error is null && recovered.Music.CurrentLyric=="第二句", "没有新问题或播放确认时也自动退出错误页，保留当前歌词");
var screenRenderer=new ScreenRenderer();
var expectedMusic=screenRenderer.Render(recovered with { Chat=new(201,"idle","","",null) }).Mono;
Check(screenRenderer.Render(recovered).Mono.SequenceEqual(expectedMusic) && !screenRenderer.Render(beforeRecovery with { Time=recovered.Time }).Mono.SequenceEqual(expectedMusic), "五秒后实际屏幕帧从语音错误页切回音乐歌词页");
screenState.Begin(202,"listening"); screenState.SetChat(202,"error",error:"临时网络错误"); screenClock.Advance(4000);
screenState.Begin(203,"listening"); screenClock.Advance(2000); screenState.SetChat(202,"error",error:"迟到的旧错误");
Check(screenState.Read().Chat.Phase=="listening" && screenState.Read().Chat.Generation==203, "旧提示到期及旧请求迟到不能关闭新的连续对话");
foreach(var activePhase in new[]{"connecting","listening","thinking","speaking"}) {
    screenState.SetChat(203,activePhase); screenClock.Advance(6000);
    Check(screenState.Read().Chat.Phase==activePhase, "提示超时不打断活动阶段："+activePhase);
}
screenState.SetChat(203,"error",error:"第二次错误"); screenClock.Advance(4000);
Check(screenState.Read().Chat.Phase=="error", "后续错误重新获得完整提示时间");
screenClock.Advance(1000); Check(screenState.Read().Chat.Phase=="idle", "后续错误也能自动恢复音乐页");
var wakeState = new DeskState(profileSettings); var usbDevice = new object(); var wifiDevice = new object();
profileSettings.Agent.Save(new(WakeEnabled:true));
Check(wakeState.Read().WakeStatus=="等待开发板", "启用唤醒但没有开发板时不显示已就绪");
wakeState.SetDevice(wifiDevice, transport:"wifi", wakeCapable:true, wakeEnabled:true);
Check(wakeState.Read().WakeStatus=="唤醒需USB连接", "WiFi 显示连接不误报支持语音唤醒");
wakeState.SetDevice(usbDevice, transport:"usb");
Check(wakeState.Read().WakeStatus=="唤醒固件未就绪", "旧固件显示明确升级提示");
wakeState.SetDevice(usbDevice, transport:"usb", wakeCapable:true);
Check(wakeState.Read().WakeStatus=="正在开启唤醒", "等待开发板确认开关后才显示已开启");
wakeState.SetDevice(usbDevice, transport:"usb", wakeCapable:true, wakeEnabled:true);
wakeState.SetDevice(wifiDevice, transport:"wifi", wakeCapable:true, wakeEnabled:true);
Check(wakeState.Read().WakeStatus=="喊“小豆包”" && wakeState.Read().Device.Transport=="usb", "同时连接时优先显示已确认的 USB 唤醒状态");
profileSettings.Agent.Save(new(WakeEnabled:false));
Check(wakeState.Read().WakeStatus=="按键讲话", "关闭唤醒保留按键讲话");
using(var profileMemory=new AgentMemory(profileSettings.DataDirectory))
using(var profileModel=new ArkModel(profileSettings.Agent))
await using(var router=new AgentRouter(profileSettings,new DeskState(profileSettings),profileMemory,profileModel,new DeviceCommands(),new WindowsAudio())) {
    profileSettings.Profile.Save(new("星星",true,"活泼的中文助手",true));
    profileMemory.Save(null,"称呼","记忆检索测试昵称",title:"昵称");
    Check(router.RoleName=="星星" && router.Context.Contains("记忆检索测试昵称"),"语音会话读取当前角色和记忆");
    profileSettings.Profile.Save(profileSettings.Profile.Read() with { MemoryEnabled=false });
    Check(!router.Context.Contains("记忆检索测试昵称") && profileMemory.List().Count==1,"暂停记忆不传用户条目且不删除数据");
}
var asr = PlanSpeech.AsrPacket(System.Text.Encoding.UTF8.GetBytes("{\"result\":{\"text\":\"把音量调到五十\"}}"), 3, false, true); asr[1]=0x93;
Check(PlanSpeech.AsrResult(asr) == ("把音量调到五十",true), "流式 ASR 终包与 gzip 文本解析");
Reject(()=>PlanSpeech.AsrResult(asr[..^2]), "拒绝不完整 ASR 响应");
var terminal = PlanSpeech.AsrPacket([0,0], 7, true, true);
Check(terminal[1]==0x23 && BinaryPrimitives.ReadInt32BigEndian(terminal.AsSpan(4))==-7, "录音结束使用负序号终包");
var emptyTerminal = PlanSpeech.AsrPacket([], 8, true, true);
Check(BinaryPrimitives.ReadInt32BigEndian(emptyTerminal.AsSpan(8)) == 20 && emptyTerminal.AsSpan(12, 2).SequenceEqual(new byte[]{0x1f,0x8b}), "整包录音结束时仍发送完整 gzip 空包");
using(var emptyInput=new MemoryStream(emptyTerminal,12,emptyTerminal.Length-12))
using(var emptyGzip=new System.IO.Compression.GZipStream(emptyInput,System.IO.Compression.CompressionMode.Decompress))
    Check(emptyGzip.ReadByte()==-1,"录音空终包可以解压且不会增加音频采样");
Check(PlanSpeech.ServiceError(45000030,"Forbidden.AgentPlanDeductNotEnabled").Message.Contains("尚未开启 Agent Plan 套餐抵扣"), "抵扣未开通显示具体原因，不误报模型不支持");
Check(!PlanSpeech.ServiceError(45000030,"unknown api-key=secret").Message.Contains("secret"), "服务错误不泄漏原始凭据内容");
var failureText=System.Text.Encoding.UTF8.GetBytes("{\"message\":\"Forbidden.AgentPlanDeductNotEnabled\"}");
var failureFrame=new byte[failureText.Length+12];failureFrame[0]=0x11;failureFrame[1]=0xf0;failureFrame[2]=0x10;
BinaryPrimitives.WriteInt32BigEndian(failureFrame.AsSpan(4),45000030);BinaryPrimitives.WriteInt32BigEndian(failureFrame.AsSpan(8),failureText.Length);failureText.CopyTo(failureFrame,12);
try{PlanSpeech.AsrResult(failureFrame);throw new Exception("expected ASR failure");}catch(IOException e){Check(e.Message.Contains("AgentPlanDeductNotEnabled"),"ASR 二进制错误帧保留抵扣原因");}
long memoryId;
using(var memory=new AgentMemory(fixture)) {
    memoryId=memory.Save(null,"音乐偏好","我喜欢周杰伦","周杰伦");
    Check(memory.Recall("放一首周杰伦的歌").Contains("我喜欢周杰伦"),"中文记忆召回");
    var revision=memory.Revision;
    memory.Delete(memoryId);
    Check(memory.Save(null,"音乐偏好","我喜欢周杰伦","",false,revision)==0 && memory.List().Count==0,"删除后拒绝迟到的自动提取");
    memoryId=memory.Save(null,"称呼","叫我小明");
    memory.Save(memoryId,"称呼","叫我小李","",false,memory.Revision);
    Check(memory.List().Single().Text=="叫我小明","自动整理不能覆盖手动修正");
    memory.AddConversation("test","你好","你好呀");
}
using(var memory=new AgentMemory(fixture)) { Check(memory.List().Single().Id==memoryId && memory.History().Count==1,"记忆及文字记录跨重启保留");memory.ClearHistory();Check(memory.List().Count==1 && memory.History().Count==0,"清空历史保留长期记忆"); }
var state = new DeskView(new(2026,9,25,14,8,36,TimeSpan.FromHours(8)), new MediaState().Read(), new(10,40,16UL*1073741824,40UL*1073741824,"RTX 5070 Ti",12,55,42),new(0,"idle","","",null),new(true,25,50,"usb","",70,true),true,"已连接",new(Temperature:29,Humidity:76,Condition:"多云",UpdatedAt:DateTimeOffset.Now,Stale:false),"等待唤醒");
var rendered=new ScreenRenderer().Render(state with { ComputerAudio = new(36, false, "Windows 默认扬声器") });File.WriteAllBytes(Path.Combine(root,".local","upgrade-preview.png"),rendered.Png);Check(rendered.Mono.Length==15000,"新版屏幕帧尺寸");
Console.WriteLine($"{passed} checks passed");

sealed class FakeTime : TimeProvider
{
    private long timestamp;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => timestamp;
    public void Advance(long milliseconds) => timestamp += milliseconds;
}
