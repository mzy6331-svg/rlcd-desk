using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace Desk.Core;

public static class Wire
{
    public const int Version = 1;
    public const int Width = 400, Height = 300, FrameBytes = Width * Height / 8;
    // DESK | version | kind (1=screen,2=PCM) | reserved(2) | generation(uint32) | body
    public static byte[] Packet(byte kind, uint generation, ReadOnlySpan<byte> body)
    {
        var packet = new byte[12 + body.Length];
        "DESK"u8.CopyTo(packet); packet[4] = Version; packet[5] = kind;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), generation);
        body.CopyTo(packet.AsSpan(12)); return packet;
    }
    public static bool TryParse(ReadOnlySpan<byte> packet, out byte kind, out uint generation)
    {
        kind = 0; generation = 0;
        if (packet.Length < 12 || !packet[..4].SequenceEqual("DESK"u8) || packet[4] != Version) return false;
        kind = packet[5]; generation = BinaryPrimitives.ReadUInt32LittleEndian(packet[8..]);
        return kind switch { 1 => packet.Length == FrameBytes + 12, 2 => packet.Length > 12 && (packet.Length - 12) % 2 == 0, _ => false };
    }
}

public static partial class GpuMath
{
    [GeneratedRegex(@"luid_(0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)_eng_(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Engine();
    public static Dictionary<string, double> Aggregate(IEnumerable<(string Name, double Value)> samples)
    {
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in samples)
        {
            if (!double.IsFinite(value) || value < 0) continue;
            var m = Engine().Match(name);
            if (!m.Success) continue;
            var key = m.Groups[1].Value + "/" + m.Groups[2].Value + "/" + m.Groups[3].Value;
            engines[key] = engines.GetValueOrDefault(key) + value;
        }
        return engines.GroupBy(e => e.Key.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Math.Clamp(g.Max(e => e.Value), 0, 100), StringComparer.OrdinalIgnoreCase);
    }
}
