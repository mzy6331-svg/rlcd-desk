using Desk.Core;

var passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); Console.WriteLine("PASS " + name); passed++; }
var parsed = Lyrics.Parse("[offset:-100]\n[00:01.50][00:03.050]你好\n[ar:作者]\n[00:02]world\n[01:99]invalid");
Check(parsed.Length == 3 && parsed[0].StartMs == 1400 && parsed[2].StartMs == 2950, "LRC 多时间戳、精度与 offset");
Check(Lyrics.Parse("[00:01]主歌词\n[00:01]译文")[0].Text == "主歌词 / 译文", "同时间戳保留译文");
var clock = new FakeTime(); var media = new MediaState(clock);
media.SetTrack("a", "甲", "歌手", 100000); media.SetLyrics("a", "[00:01]第一句\n[00:03]第二句\n[00:08]第三句");
media.SetPlayback("a", 1100, true); clock.Advance(2200);
Check(media.Read().CurrentLyric == "第二句" && media.Read().PositionMs == 3300, "播放插值切换歌词");
media.SetPlayback("a", 1200, true);
Check(media.Read().CurrentLyric == "第一句" && media.Read().PositionMs == 1200, "向后拖动立即重锚定");
media.SetPlayback("a", 1800, false); clock.Advance(1500);
Check(media.Read().PositionMs == 1800, "暂停冻结进度");
media.SetTrack("b", "乙", "歌手", 90000);
Check(!media.SetLyrics("a", "[00:01]旧歌词") && media.Read().CurrentLyric == "", "迟到歌词不能污染新歌曲");
Check(!media.SetPlayback("a", 8800, true), "旧歌曲进度不能改变当前歌曲");
media.SetPlayback("b", 0, true); clock.Advance(10000);
Check(!media.Read().Connected && media.Read().PositionMs <= 5000, "失联标记与进度上限");
media.SetPlayback("b", 1234, false);
Check(media.Read().Connected && media.Read().PositionMs == 1234, "重连以真实进度覆盖缓存");
media.SetLyrics("b", "[ar:作者]"); Check(media.Read().LyricStatus == "none", "没有时间轴时明确显示暂无歌词");
var gpu = GpuMath.Aggregate(new[] { ("pid_1_luid_0x00000000_0x00000001_phys_0_eng_0_engtype_3D", 25.0),
    ("pid_2_luid_0x00000000_0x00000001_phys_0_eng_0_engtype_3D", 20.0),
    ("pid_1_luid_0x00000000_0x00000001_phys_0_eng_1_engtype_Copy", 30.0) });
Check(gpu.Values.Single() == 45, "GPU 同引擎跨进程求和，不同引擎取最大值");
var packet = Wire.Packet(1, 42, new byte[Wire.FrameBytes]);
Check(Wire.TryParse(packet, out var kind, out var generation) && kind == 1 && generation == 42, "400×300 帧封包");
Check(!Wire.TryParse(packet[..^1], out _, out _), "拒绝截断的显示帧");
Check(!Wire.TryParse(Wire.Packet(2, 1, [1,2,3]), out _, out _), "拒绝奇数字节 PCM 帧");
Console.WriteLine($"{passed} checks passed");

sealed class FakeTime : TimeProvider
{
    private long timestamp;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => timestamp;
    public void Advance(long milliseconds) => timestamp += milliseconds;
}
