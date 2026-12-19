"""USB envelope: RLC1 + payload length LE32 + IEEE CRC32 LE32 + payload."""
import struct
import zlib

MAGIC = b'RLC1'
MAX_PAYLOAD = 32768

def packet(payload):
    if not 0 < len(payload) <= MAX_PAYLOAD:
        raise ValueError('Invalid USB payload size')
    return MAGIC + struct.pack('<II', len(payload), zlib.crc32(payload)) + payload

class Decoder:
    def __init__(self):
        self.buffer = bytearray()

    def feed(self, data):
        self.buffer.extend(data)
        packets = []
        while True:
            start = self.buffer.find(MAGIC)
            if start < 0:
                self.buffer[:] = self.buffer[-3:]
                break
            if start:
                del self.buffer[:start]
            if len(self.buffer) < 12:
                break
            size, checksum = struct.unpack_from('<II', self.buffer, 4)
            if not 0 < size <= MAX_PAYLOAD:
                del self.buffer[0]
                continue
            if len(self.buffer) < size + 12:
                break
            body = bytes(self.buffer[12:12+size])
            if zlib.crc32(body) != checksum:
                del self.buffer[0]
                continue
            del self.buffer[:12+size]
            packets.append(body)
        return packets
