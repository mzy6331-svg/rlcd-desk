"""Ordered USB voice output, with bounded storage and generation cancellation."""
from collections import deque
import json
import struct


class VoiceOutput:
    def __init__(self):
        self.pending = deque()
        self.stream_id = None
        self.bytes = 0

    def interrupt(self):
        self.pending.clear()
        self.stream_id = None
        self.bytes = 0

    def control(self, message):
        kind, stream = message.get('type'), message.get('streamId')
        if kind not in ('voice.ready', 'voice.output', 'voice.audioEnd', 'voice.cancelled', 'device.volume', 'device.wake'):
            return False
        reset = False
        if kind == 'voice.output':
            self.interrupt(); self.stream_id = stream; reset = True
        elif kind == 'voice.cancelled' and stream == self.stream_id:
            self.interrupt(); reset = True
        elif kind == 'voice.audioEnd' and stream != self.stream_id:
            return False
        self.pending.append((False, json.dumps(message, separators=(',', ':')).encode('utf-8')))
        return reset

    def audio(self, payload):
        if len(payload) <= 12 or (len(payload) - 12) % 2 or payload[:8] != b'DESK\x01\x02\0\0':
            return
        if struct.unpack_from('<I', payload, 8)[0] != self.stream_id:
            return
        if self.bytes + len(payload) - 12 > 256 * 1024:
            raise BufferError('USB audio queue full')
        for offset in range(12, len(payload), 4096):
            chunk = payload[:12] + payload[offset:offset + 4096]
            self.pending.append((True, chunk)); self.bytes += len(chunk) - 12

    def take(self):
        if not self.pending:
            return None
        audio, payload = self.pending.popleft()
        if audio:
            self.bytes -= len(payload) - 12
        return audio, payload
