"""Local hardware output test: one short tone, cancellation and stale-audio rejection.
Run only while the companion is stopped. No microphone audio is requested or saved.
"""
import argparse
import json
import math
import struct
import time
import wave
from pathlib import Path
import serial
from usb_protocol import Decoder, packet

parser = argparse.ArgumentParser()
parser.add_argument('--port', default='COM3')
parser.add_argument('--wav', type=Path, help='Play one existing 24 kHz mono PCM16 WAV and verify completion')
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
connection = serial.Serial(port=None, baudrate=921600, timeout=.01, write_timeout=2)
connection.dtr = False; connection.rts = False; connection.port = args.port
decoder = Decoder(); messages = []; last_frame = 0; sequence = 0
frame = (root / 'firmware/main/usb_waiting.bin').read_bytes()

def send(body): connection.write(packet(body))
def control(kind, stream): send(json.dumps(dict(type=kind, streamId=stream)).encode())
def pump(seconds):
    global last_frame, sequence
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if time.monotonic() - last_frame > .5:
            sequence += 1; send(b'DESK\x01\x01\0\0' + struct.pack('<I', sequence) + frame); last_frame = time.monotonic()
        for body in decoder.feed(connection.read(max(1, min(connection.in_waiting, 4096)))):
            try: messages.append(json.loads(body))
            except (ValueError, UnicodeError): pass

def audio(stream, data):
    for offset in range(0, len(data), 4096):
        start = len(messages)
        send(b'DESK\x01\x02\0\0' + struct.pack('<I', stream) + data[offset:offset+4096])
        until = time.monotonic() + 2
        while time.monotonic() < until:
            pump(.01)
            if any(m.get('type') == 'audio.ack' and m.get('streamId') == stream for m in messages[start:]): break
        else: raise RuntimeError('Audio packet was not acknowledged')

with connection:
    pump(1)
    if args.wav:
        with wave.open(str(args.wav), 'rb') as wav:
            if (wav.getnchannels(), wav.getsampwidth(), wav.getframerate(), wav.getcomptype()) != (1, 2, 24000, 'NONE'):
                raise ValueError('Expected 24 kHz mono PCM16 WAV')
            if not 0 < wav.getnframes() <= 24000 * 30:
                raise ValueError('Expected at most 30 seconds of audio')
            data = wav.readframes(wav.getnframes())
        stream = int(time.time()) & 0xffffffff
        control('voice.output', stream); audio(stream, data); control('voice.audioEnd', stream)
        pump(len(data)/48000 + 3)
        assert any(m.get('type') == 'voice.played' and m.get('streamId') == stream for m in messages), 'Missing playback completion'
        heartbeat = [m for m in messages if m.get('type') == 'heartbeat'][-1]
        assert heartbeat['playedBytes'] == len(data), 'PCM byte count mismatch'
        summary = dict(output_test='passed', pcm_bytes=len(data), audio_seconds=len(data)/48000,
                       source=str(args.wav.resolve()), final_heartbeat=heartbeat)
        (root / '.local/usb-realtime-playback.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
        print(json.dumps(summary))
        raise SystemExit(0)
    tone = b''.join(struct.pack('<h', int(6000 * min(1, i/240, (11999-i)/240) * math.sin(2*math.pi*660*i/24000))) for i in range(12000))
    control('voice.output', 4001001); audio(4001001, tone); control('voice.audioEnd', 4001001)
    pump(3)
    assert any(m.get('type') == 'voice.played' and m.get('streamId') == 4001001 for m in messages), 'Missing playback completion'
    heartbeats = [m for m in messages if m.get('type') == 'heartbeat']
    assert heartbeats[-1]['playedBytes'] == len(tone), 'PCM byte count mismatch'
    control('voice.output', 4001002)
    audio(4001002, bytes(24000))
    control('voice.cancelled', 4001002)
    pump(.2)
    # A late output marker/audio belonging to the canceled answer must be ignored.
    control('voice.output', 4001002); audio(4001002, bytes(48000)); control('voice.audioEnd', 4001002)
    pump(3)
    assert not any(m.get('type') == 'voice.played' and m.get('streamId') == 4001002 for m in messages), 'Canceled answer resumed'
    heartbeat = [m for m in messages if m.get('type') == 'heartbeat'][-1]
    assert heartbeat['voice'] == 'idle'
    assert heartbeat['recordedBytes'] == 0, 'Microphone captured without a button press'
    assert heartbeat['playedBytes'] < 24000, 'Canceled answer was fully played'
    summary = dict(output_test='passed', completion_id=4001001, tone_bytes=len(tone), final_heartbeat=heartbeat)
    (root / '.local/usb-audio-verification.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
    print(json.dumps(summary))
