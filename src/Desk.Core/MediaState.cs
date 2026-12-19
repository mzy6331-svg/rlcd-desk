using System.Globalization;
using System.Text.RegularExpressions;

namespace Desk.Core;

public sealed record LyricLine(long StartMs, string Text);
public sealed record MediaView(string TrackId, string Title, string Artist, long DurationMs,
    long PositionMs, bool Playing, bool Connected, string LyricStatus,
    string PreviousLyric, string CurrentLyric, string NextLyric);

public static partial class Lyrics
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex Timestamp();
    [GeneratedRegex(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase)]
    private static partial Regex Offset();

    public static LyricLine[] Parse(string text)
    {
        var offset = Offset().Matches(text).Select(m => long.TryParse(m.Groups[1].Value, out var v) ? v : 0).LastOrDefault();
        var result = new List<LyricLine>();
        foreach (var raw in text.Split('\n'))
        {
            var matches = Timestamp().Matches(raw);
            if (matches.Count == 0) continue;
            var body = Timestamp().Replace(raw, "").Trim();
            foreach (Match m in matches)
            {
                var seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                if (seconds >= 60) continue;
                var ms = m.Groups[3].Success ? int.Parse(m.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture) : 0;
                var time = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60000L + seconds * 1000L + ms + offset;
                result.Add(new(Math.Max(0, time), body));
            }
        }
        return result.OrderBy(l => l.StartMs).GroupBy(l => l.StartMs)
            .Select(g => new LyricLine(g.Key, string.Join(" / ", g.Select(l => l.Text).Where(t => t.Length > 0).Distinct())))
            .ToArray();
    }
}

// One clock and lock protect both playback anchors and asynchronous lyric results.
public sealed class MediaState(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly object gate = new();
    private string id = "", title = "等待网易云连接", artist = "", status = "unavailable";
    private long duration, position, anchor, heartbeat;
    private bool playing, connected;
    private LyricLine[] lines = [];

    public void Touch()
    {
        lock (gate) { connected = true; heartbeat = clock.GetTimestamp(); }
    }

    public void Disconnect()
    {
        lock (gate) { position = Position(); anchor = clock.GetTimestamp(); connected = false; playing = false; }
    }

    public void SetTrack(string trackId, string name, string artistName, long durationMs)
    {
        lock (gate)
        {
            Touch();
            if (id != trackId)
            {
                id = trackId; position = 0; playing = false; anchor = clock.GetTimestamp();
                lines = []; status = string.IsNullOrEmpty(id) ? "unavailable" : "loading";
            }
            title = name; artist = artistName; duration = Math.Max(0, durationMs);
        }
    }

    public bool SetPlayback(string trackId, long positionMs, bool isPlaying)
    {
        lock (gate)
        {
            if (trackId != id) return false;
            Touch(); position = Math.Max(0, positionMs); anchor = clock.GetTimestamp(); playing = isPlaying;
            return true;
        }
    }

    public bool SetLyrics(string trackId, string lrc, string lyricStatus = "ready")
    {
        lock (gate)
        {
            if (trackId != id) return false;
            lines = Lyrics.Parse(lrc);
            status = lyricStatus == "ready" && lines.Length == 0 ? "none" : lyricStatus;
            return true;
        }
    }

    private bool IsConnected() => connected && clock.GetElapsedTime(heartbeat).TotalSeconds < 5;
    private long Position()
    {
        var elapsed = playing && connected ? Math.Min(clock.GetElapsedTime(anchor).TotalMilliseconds,
            Math.Max(0, clock.GetElapsedTime(anchor, heartbeat).TotalMilliseconds) + 5000) : 0;
        var value = position + (long)elapsed;
        return duration > 0 ? Math.Clamp(value, 0, duration) : Math.Max(0, value);
    }

    public MediaView Read()
    {
        lock (gate)
        {
            var pos = Position();
            var index = -1;
            for (var i = 0; i < lines.Length && lines[i].StartMs <= pos; i++) index = i;
            return new(id, title, artist, duration, pos, playing && IsConnected(), IsConnected(), status,
                index > 0 ? lines[index - 1].Text : "",
                index >= 0 ? lines[index].Text : "",
                index + 1 < lines.Length ? lines[index + 1].Text : "");
        }
    }
}
