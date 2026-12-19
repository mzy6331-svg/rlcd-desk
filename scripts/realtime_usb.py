"""Bounded USB KEY capture/playback for the standalone realtime verification.

Only KEY-triggered audio is captured. PCM stays in memory; BOOT cancels.
The caller must release the companion's serial connection before opening this.
"""
import asyncio
import contextlib
import json
import struct
import time
from pathlib import Path

import serial
from usb_protocol import Decoder, packet


class UsbVoiceProbe:
    def __init__(self, port):
        self.connection = serial.Serial(port=None, baudrate=921600, timeout=0, write_timeout=2)
        self.connection.dtr = False
        self.connection.rts = False
        self.connection.port = port
        self.decoder = Decoder()
        root = Path(__file__).resolve().parents[1]
        self.frame = (root / '.local/voice-test.bin').read_bytes()
        self.stream = None
        self.pcm = bytearray()
        self.ended = asyncio.Event()
        self.ack = asyncio.Event()
        self.played = asyncio.Event()
        self.cancelled = False
        self.error = None
        self.task = None
        self.heartbeat = {}
        self.history = []
        self.started = time.monotonic()

    def send(self, body):
        self.connection.write(packet(body))

    def control(self, kind, stream=None):
        self.send(json.dumps(dict(type=kind, streamId=self.stream if stream is None else stream,
                                  sampleRate=24000)).encode())

    async def start(self):
        self.connection.open()
        self.task = asyncio.create_task(self.pump())

    def check(self):
        if self.error:
            raise RuntimeError(self.error)
        if self.cancelled:
            raise RuntimeError('USB voice test received a cancellation signal')

    async def wait(self, event, timeout):
        deadline = time.monotonic() + timeout
        while not event.is_set():
            self.check()
            if time.monotonic() >= deadline:
                raise TimeoutError('USB voice event timed out')
            await asyncio.sleep(.01)
        self.check()

    async def pump(self):
        sequence = 0
        last_frame = 0
        try:
            while True:
                if time.monotonic() - last_frame > .5:
                    sequence += 1
                    self.send(b'DESK\x01\x01\0\0' + struct.pack('<I', sequence) + self.frame)
                    last_frame = time.monotonic()
                for body in self.decoder.feed(self.connection.read(min(self.connection.in_waiting, 16384))):
                    if len(body) > 12 and body[:8] == b'DESK\x01\x02\0\0':
                        if struct.unpack_from('<I', body, 8)[0] == self.stream and not self.ended.is_set():
                            if len(body[12:]) % 2 or len(self.pcm) + len(body[12:]) > 48000 * 30:
                                raise ValueError('Invalid or oversized USB recording')
                            self.pcm.extend(body[12:])
                        continue
                    try:
                        message = json.loads(body)
                    except (ValueError, UnicodeError):
                        continue
                    kind = message.get('type')
                    stream = message.get('streamId')
                    if kind in ('voice.begin', 'voice.end', 'voice.cancel', 'voice.played'):
                        self.history.append({'type': kind, 'seconds': round(time.monotonic()-self.started, 2),
                                             'currentStream': stream == self.stream})
                    if kind == 'heartbeat':
                        self.heartbeat = message
                    elif kind == 'voice.begin':
                        if self.stream is not None:
                            self.control('voice.cancelled', stream)
                            self.cancelled = True
                            continue
                        if message.get('sampleRate') != 24000:
                            raise ValueError('Expected 24 kHz board microphone')
                        self.stream = stream
                        self.control('voice.ready')
                        print(json.dumps({'stage': 'usb_key_recording'}), flush=True)
                    elif stream == self.stream:
                        if kind == 'voice.end': self.ended.set()
                        elif kind == 'voice.cancel': self.cancelled = True
                        elif kind == 'audio.ack': self.ack.set()
                        elif kind == 'voice.played': self.played.set()
                await asyncio.sleep(.005)
        except Exception as exc:
            self.error = type(exc).__name__ + ': USB connection failed'

    async def capture(self):
        await self.wait(self.ended, 120)
        if len(self.pcm) < 4800:
            raise ValueError('USB recording too short')
        return bytes(self.pcm)

    async def playback(self, pcm):
        self.check()
        self.control('voice.output')
        for offset in range(0, len(pcm), 4096):
            self.ack.clear()
            self.send(b'DESK\x01\x02\0\0' + struct.pack('<I', self.stream) + pcm[offset:offset+4096])
            await self.wait(self.ack, 3)
        self.control('voice.audioEnd')
        await self.wait(self.played, len(pcm)/48000 + 5)
        # Wait for the next telemetry packet so byte counts reflect completed playback.
        await asyncio.sleep(1.2)
        self.check()
        if self.heartbeat.get('playedBytes') != len(pcm):
            raise RuntimeError('USB playback byte count mismatch')
        return {'playedBytes': len(pcm), 'completionReceived': True}

    async def close(self):
        if self.connection.is_open and self.stream is not None:
            with contextlib.suppress(Exception): self.control('voice.cancelled')
        if self.task:
            self.task.cancel()
            await asyncio.gather(self.task, return_exceptions=True)
        self.connection.close()
