"""Physical KEY microphone transport check. Discards PCM; saves only level/counts."""
import argparse
import json
import math
import struct
import time
from pathlib import Path
import serial
from usb_protocol import Decoder, packet

parser = argparse.ArgumentParser(); parser.add_argument('--port', default='COM3'); parser.add_argument('--seconds', type=int, default=60)
args = parser.parse_args(); root = Path(__file__).resolve().parents[1]
connection = serial.Serial(port=None, baudrate=921600, timeout=.01, write_timeout=2)
connection.dtr = False; connection.rts = False; connection.port = args.port
decoder = Decoder(); current = None; total = 0; energy = 0; peak = 0; began = 0; completed = False
frame = (root / '.local/voice-test.bin').read_bytes(); sequence = 0; last_frame = 0
with connection:
    deadline = time.monotonic() + args.seconds
    while time.monotonic() < deadline and not completed:
        if time.monotonic() - last_frame > .5:
            sequence += 1; connection.write(packet(b'DESK\x01\x01\0\0' + struct.pack('<I', sequence) + frame)); last_frame = time.monotonic()
        for body in decoder.feed(connection.read(max(1, min(connection.in_waiting, 4096)))):
            if len(body) > 12 and body[:8] == b'DESK\x01\x02\0\0':
                if struct.unpack_from('<I', body, 8)[0] == current:
                    for (sample,) in struct.iter_unpack('<h', body[12:]):
                        energy += sample * sample; peak = max(peak, abs(sample)); total += 1
                continue
            try: message = json.loads(body)
            except (ValueError, UnicodeError): continue
            kind, stream = message.get('type'), message.get('streamId')
            if kind == 'voice.begin':
                current = stream; total = energy = peak = 0; began = time.monotonic()
                assert message.get('sampleRate') == 24000
                connection.write(packet(json.dumps(dict(type='voice.ready', streamId=current, sampleRate=24000)).encode()))
                print('Physical KEY pressed; receiving local audio', flush=True)
            elif kind == 'voice.cancel': current = None
            elif kind == 'voice.end' and stream == current:
                summary = dict(sampleRate=24000, samples=total, audioSeconds=round(total/24000, 3), elapsedSeconds=round(time.monotonic()-began, 3), rms=round(math.sqrt(energy/max(total,1))), peak=peak, pcmSaved=False, cloudCalled=False)
                connection.write(packet(json.dumps(dict(type='voice.cancelled', streamId=current)).encode()))
                (root / '.local/usb-microphone-verification.json').write_text(json.dumps(summary, indent=2), encoding='utf-8')
                print(json.dumps(summary), flush=True); completed = True
    if not completed: print('No completed physical KEY recording; microphone acceptance remains pending', flush=True)
