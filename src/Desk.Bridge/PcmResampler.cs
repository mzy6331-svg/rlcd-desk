using System.Buffers.Binary;

namespace Desk.Bridge;

// Stateful, band-limited 24 -> 16 kHz conversion for the board's validated codec clock.
public sealed class PcmResampler(int inputRate)
{
    private readonly List<double> samples = Enumerable.Repeat(0.0, 24).ToList();
    private double position = 12;
    public byte[] Convert(byte[] pcm)
    {
        if (pcm.Length % 2 != 0 || inputRate is not (16000 or 24000)) throw new InvalidDataException("PCM 采样格式无效。");
        if (inputRate == 16000) return pcm;
        for (var i = 0; i < pcm.Length; i += 2) samples.Add(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i, 2)));
        using var result = new MemoryStream(); Span<byte> value = stackalloc byte[2];
        const int radius = 12; const double cutoff = .30;
        while (position + radius < samples.Count)
        {
            double sum = 0, weight = 0;
            for (var i = (int)Math.Ceiling(position - radius); i <= position + radius; i++)
            {
                var distance = i - position;
                var sinc = Math.Abs(distance) < 1e-9 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * distance) / (Math.PI * distance);
                var coefficient = sinc * (.5 + .5 * Math.Cos(Math.PI * distance / radius));
                sum += samples[i] * coefficient; weight += coefficient;
            }
            BinaryPrimitives.WriteInt16LittleEndian(value, (short)Math.Clamp(Math.Round(sum / weight), short.MinValue, short.MaxValue)); result.Write(value);
            position += 1.5;
        }
        var remove = (int)position - radius;
        if (remove > 0) { samples.RemoveRange(0, remove); position -= remove; }
        return result.ToArray();
    }
}
