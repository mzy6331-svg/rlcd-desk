using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Desk.Bridge;

public sealed record DoubaoEvent(int Type, int Event, string SessionId, byte[] Payload);

public static class DoubaoProtocol
{
    public static byte[] Encode(int eventId, string? sessionId, byte[] payload, bool audio = false)
    {
        using var output = new MemoryStream();
        output.Write([0x11, audio ? (byte)0x24 : (byte)0x14, audio ? (byte)0 : (byte)0x10, 0]);
        void Number(int value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); output.Write(bytes); }
        Number(eventId);
        if (eventId is not (1 or 2)) { var id = Encoding.UTF8.GetBytes(sessionId ?? ""); Number(id.Length); output.Write(id); }
        Number(payload.Length); output.Write(payload); return output.ToArray();
    }
    public static DoubaoEvent Decode(byte[] packet)
    {
        if (packet.Length < 8 || packet[0] >> 4 != 1 || (packet[0] & 15) == 0) throw new InvalidDataException("豆包响应头无效。");
        var position = (packet[0] & 15) * 4; var type = packet[1] >> 4; var flags = packet[1] & 15;
        int Number() { if (position + 4 > packet.Length) throw new InvalidDataException("豆包响应被截断。"); var n = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(position, 4)); position += 4; return n; }
        byte[] Bytes() { var n = Number(); if (n < 0 || n > 2 * 1024 * 1024 || n > packet.Length - position) throw new InvalidDataException("豆包响应长度无效。"); var bytes = packet.AsSpan(position, n).ToArray(); position += n; return bytes; }
        if (type == 15) { var code = Number(); throw new IOException($"豆包实时语音返回错误码 {code}。请检查模型、凭据和服务权限。"); }
        if (type is not (9 or 11 or 12)) throw new InvalidDataException("未知豆包响应类型。");
        if ((flags & 1) != 0) _ = Number();
        var eventId = (flags & 4) != 0 ? Number() : 0;
        var session = (flags & 4) != 0 ? Encoding.UTF8.GetString(Bytes()) : "";
        var payload = Bytes();
        if (position != packet.Length) throw new InvalidDataException("豆包响应包含多余字节。");
        if ((packet[2] & 15) == 1)
        {
            using var gzip = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
            using var result = new MemoryStream(); var block = new byte[8192]; int size;
            while ((size = gzip.Read(block)) > 0) { if (result.Length + size > 2 * 1024 * 1024) throw new InvalidDataException("豆包解压数据过大。"); result.Write(block, 0, size); }
            payload = result.ToArray();
        }
        else if ((packet[2] & 15) != 0) throw new InvalidDataException("不支持的豆包压缩方式。");
        return new(type, eventId, session, payload);
    }
    public static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value);
}
