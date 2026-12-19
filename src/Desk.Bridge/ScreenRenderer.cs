using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Desk.Core;

namespace Desk.Bridge;

public sealed class ScreenRenderer
{
    public (byte[] Png, byte[] Mono) Render(DeskView view)
    {
        using var bitmap = new Bitmap(Wire.Width, Wire.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White); g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
            using var pen = new Pen(Color.Black);
            Box(g, pen, 3, 3, 394, 76); Box(g, pen, 3, 84, 130, 179);
            Box(g, pen, 138, 84, 259, 179); Box(g, pen, 3, 268, 394, 29);
            Text(g, ChineseDate.Label(view.Time), 12, 8, 378, 21, 14, true);
            Text(g, view.Time.ToString("HH:mm:ss"), 10, 29, 208, 43, 34, true);
            g.DrawLine(pen, 222, 32, 222, 69);
            var weather = view.Weather ?? new();
            Text(g, $"中山 · {weather.Condition}" + (weather.Stale && weather.UpdatedAt is not null ? " *" : ""), 232, 31, 155, 21, 13);
            Text(g, $"{(weather.Temperature is { } t ? $"{t:F0}°C" : "--°C")}   湿度 {(weather.Humidity is { } h ? $"{h:F0}%" : "--%")}", 232, 53, 157, 21, 14);
            Text(g, "电脑状态", 12, 91, 113, 20, 12, true);
            Meter(g, pen, "CPU", view.Metrics.CpuPercent, view.Metrics.CpuTemperature is { } cpuT ? $"{cpuT:F0}°C" : "--°C", 114);
            Meter(g, pen, "GPU", view.Metrics.GpuPercent, view.Metrics.GpuTemperature is { } gpuT ? $"{gpuT:F0}°C" : "--°C", 156);
            var memory = view.Metrics.TotalMemoryBytes > 0 ? $"{view.Metrics.UsedMemoryBytes / 1073741824.0:F1}/{view.Metrics.TotalMemoryBytes / 1073741824.0:F0}G" : "--";
            Meter(g, pen, "内存", view.Metrics.MemoryPercent, memory, 198);
            g.FillRectangle(Brushes.Black, 12, 242, 112, 15);
            Text(g, view.Chat.Phase == "idle" ? view.WakeStatus : Phase(view.Chat.Phase), 15, 242, 107, 15, 10, false, true);
            if (view.Chat.Phase is "listening" or "connecting" or "thinking" or "speaking" or "error")
            {
                Text(g, "AI · 语音对话", 150, 92, 231, 24, 14, true);
                g.DrawLine(pen, 150, 119, 384, 119);
                Text(g, view.Chat.Question.Length > 0 ? view.Chat.Question : "按住 KEY 说话，松开发送", 150, 125, 232, 35, 13);
                Text(g, view.Chat.Error ?? (view.Chat.Answer.Length > 0 ? view.Chat.Answer : Phase(view.Chat.Phase)), 150, 164, 232, 90, 14);
            }
            else
            {
                Text(g, view.Music.Connected ? (view.Music.Playing ? "▶ 正在播放" : "Ⅱ 已暂停") : "网易云未连接", 150, 92, 232, 24, 14);
                g.DrawLine(pen, 150, 119, 384, 119);
                Text(g, view.Music.Title, 150, 125, 232, 37, 15, true);
                Text(g, view.Music.Artist, 150, 164, 232, 21, 12);
                g.DrawLine(pen, 151, 196, 382, 196);
                if (view.Music.DurationMs > 0) g.FillEllipse(Brushes.Black, 148 + (float)(231 * Math.Clamp(view.Music.PositionMs / (double)view.Music.DurationMs, 0, 1)), 193, 6, 6);
                Text(g, Time(view.Music.PositionMs), 150, 200, 92, 18, 10);
                Text(g, Time(view.Music.DurationMs), 345, 200, 40, 18, 10);
                var lyric = view.Music.CurrentLyric;
                if (lyric.Length == 0) lyric = view.Music.LyricStatus switch { "loading" => "正在获取歌词…", "none" => "纯音乐 / 暂无歌词", "error" => "歌词获取失败", _ => view.Music.NextLyric.Length > 0 ? view.Music.NextLyric : "等待歌词" };
                Text(g, lyric, 150, 220, 232, 37, 14);
            }
            Text(g, view.Device.Connected ? view.Device.Transport switch { "usb" => "USB 已连接", "wifi" => "Wi-Fi 已连接", _ => "设备已连接" } : "等待开发板", 12, 274, 104, 18, 11);
            Text(g, view.Device.Volume is { } volume ? $"开发板 {volume}%" : "开发板 --", 128, 274, 118, 18, 11);
            Text(g, view.ComputerAudio?.Volume is { } pcVolume ? view.ComputerAudio.Muted ? "电脑 静音" : $"电脑音量 {pcVolume}%" : "电脑音量 --", 267, 274, 124, 18, 11);
        }
        var mono = new byte[Wire.FrameBytes];
        for (var y = 0; y < Wire.Height; y++)
            for (var x = 0; x < Wire.Width; x++)
                if (bitmap.GetPixel(x, y).R < 128) mono[(y * Wire.Width + x) / 8] |= (byte)(0x80 >> (x & 7));
        using var output = new MemoryStream(); bitmap.Save(output, ImageFormat.Png);
        return (output.ToArray(), mono);
    }
    private static string Time(long ms) => $"{ms / 60000:00}:{ms / 1000 % 60:00}";
    public static string Phase(string phase) => phase switch { "listening" => "正在听…", "connecting" => "连接语音服务…", "thinking" => "正在思考…", "speaking" => "正在回答…", "error" => "语音提示", _ => "语音助手 · 空闲" };
    private static void Meter(Graphics g, Pen pen, string label, double? percent, string detail, int y)
    {
        Text(g, label, 12, y, 40, 17, 11, true);
        Text(g, percent is { } p ? $"{p:F0}%" : "--", 51, y, 35, 17, 11);
        Text(g, detail, label == "内存" ? 53 : 89, label == "内存" ? y + 15 : y, label == "内存" ? 75 : 38, 17, 10);
        g.DrawRectangle(pen, 12, y + 29, 112, 7);
        if (percent is { } value) g.FillRectangle(Brushes.Black, 14, y + 31, (int)(108 * Math.Clamp(value, 0, 100) / 100), 3);
    }
    private static void Text(Graphics g, string text, int x, int y, int w, int h, float size, bool bold = false, bool inverse = false)
    {
        using var font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter };
        g.DrawString(text, font, inverse ? Brushes.White : Brushes.Black, new RectangleF(x, y, w, h), format);
    }
    private static void Box(Graphics g, Pen pen, int x, int y, int w, int h)
    {
        using var path = new GraphicsPath(); const int d = 10;
        path.AddArc(x, y, d, d, 180, 90); path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90); path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure(); g.DrawPath(pen, path);
    }
}
