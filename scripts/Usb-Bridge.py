"""Local USB-to-device-WebSocket bridge. Pairing credentials arrive through stdin."""
import argparse
import ctypes
import json
import queue
import struct
import sys
import threading
import time
import serial
import websocket
from usb_protocol import Decoder, packet
from usb_voice import VoiceOutput

parser = argparse.ArgumentParser()
parser.add_argument('--parent', type=int, required=True)
args = parser.parse_args()
config = json.loads(sys.stdin.readline())
if not config['port'].startswith('COM') or not config['port'][3:].isdigit():
    raise SystemExit('Invalid serial port')
url = f"ws://127.0.0.1:{int(config['bridgePort'])}/ws/device?token={config['token']}"
kernel = ctypes.WinDLL('kernel32', use_last_error=True)
kernel.OpenProcess.restype = ctypes.c_void_p
kernel.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
kernel.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
kernel.CloseHandle.argtypes = [ctypes.c_void_p]
parent = kernel.OpenProcess(0x100000, False, args.parent)
if not parent:
    raise SystemExit('Parent process unavailable')

def alive():
    return kernel.WaitForSingleObject(parent, 0) == 258

def session():
    connection = serial.Serial(port=None, baudrate=921600, timeout=0.1, write_timeout=2)
    connection.dtr = False
    connection.rts = False
    connection.port = config['port']
    connection.open()
    ws = None
    reader = None
    done = threading.Event()
    inbox = queue.Queue(maxsize=128)
    failures = []
    try:
        ws = websocket.create_connection(url, timeout=3, suppress_origin=True, http_no_proxy=['127.0.0.1'])
        ws.settimeout(0.05)
        def read_serial():
            decoder = Decoder()
            try:
                while not done.is_set():
                    for body in decoder.feed(connection.read(max(1, min(connection.in_waiting, 4096)))):
                        try:
                            inbox.put(body, timeout=1)
                        except queue.Full:
                            raise OSError('USB input queue full')
            except (serial.SerialException, OSError) as error:
                failures.append(type(error).__name__)
                done.set()
        reader = threading.Thread(target=read_serial, daemon=True)
        reader.start()
        print('USB transport opened', flush=True)
        latest = None
        outstanding = None
        sent_at = 0
        last_seen = time.monotonic()
        last_report = last_seen
        frames = 0
        telemetry = {}
        voice_output = VoiceOutput()
        audio_outstanding = None
        ws.settimeout(0.005)
        while alive() and not done.is_set():
            try:
                opcode, data = ws.recv_data()
                if opcode == websocket.ABNF.OPCODE_CLOSE:
                    break
                if opcode == websocket.ABNF.OPCODE_BINARY and len(data) == 15012 and data[:6] == b'DESK\x01\x01':
                    latest = data
                elif opcode == websocket.ABNF.OPCODE_BINARY:
                    voice_output.audio(data)
                elif opcode == websocket.ABNF.OPCODE_TEXT:
                    message = json.loads(data)
                    if voice_output.control(message):
                        audio_outstanding = None
            except websocket.WebSocketTimeoutException:
                pass
            while not inbox.empty():
                body = inbox.get_nowait()
                if len(body) > 12 and body[:8] == b'DESK\x01\x02\0\0' and (len(body) - 12) % 2 == 0:
                    ws.send_binary(body)
                    continue
                try:
                    message = json.loads(body)
                except (ValueError, UnicodeError):
                    continue
                if not isinstance(message, dict):
                    continue
                if message.get('type') == 'frame.ack' and message.get('seq') == outstanding:
                    outstanding = None
                    frames += 1
                    last_seen = time.monotonic()
                elif message.get('type') == 'heartbeat':
                    telemetry = {key: message.get(key) for key in ('firmware', 'frames', 'invalid', 'drawMs', 'transport', 'wifi', 'voice', 'micRms', 'recordedBytes', 'playedBytes', 'wakeCapable', 'wakeEnabled', 'wakeCount', 'wakeCues', 'followupCount', 'wakeDropped', 'wakeMaxUs')}
                    last_seen = time.monotonic()
                    message.setdefault('transport', 'usb')
                    ws.send(json.dumps(message, separators=(',', ':')))
                elif message.get('type') == 'audio.ack':
                    if audio_outstanding and message.get('streamId') == audio_outstanding[0]:
                        audio_outstanding = None
                elif message.get('type') in ('voice.begin', 'voice.end', 'voice.cancel', 'voice.played', 'device.volume.result'):
                    if message['type'] in ('voice.begin', 'voice.cancel'):
                        voice_output.interrupt(); audio_outstanding = None
                    ws.send(json.dumps(message, separators=(',', ':')))
            now = time.monotonic()
            if now - last_seen > 8 or (outstanding is not None and now - sent_at > 3) or (audio_outstanding and now - audio_outstanding[1] > 3):
                raise TimeoutError('Device response timeout')
            if audio_outstanding is None:
                item = voice_output.take()
                if item:
                    is_audio, payload = item
                    encoded = packet(payload)
                    if connection.write(encoded) != len(encoded):
                        raise OSError('Incomplete audio write')
                    if is_audio:
                        audio_outstanding = (struct.unpack_from('<I', payload, 8)[0], now)
            if latest is not None and outstanding is None:
                data = latest
                latest = None
                outstanding = struct.unpack_from('<I', data, 8)[0]
                encoded = packet(data)
                if connection.write(encoded) != len(encoded):
                    raise OSError('Incomplete serial write')
                sent_at = now
            if now - last_report > 10:
                print(f'USB acknowledged frames={frames} device={json.dumps(telemetry)}', flush=True)
                last_report = now
        if failures:
            raise OSError('Serial reader stopped')
    finally:
        done.set()
        if ws is not None:
            ws.close(timeout=0.2)
        if reader is not None:
            reader.join(timeout=0.3)
        connection.close()

try:
    while alive():
        try:
            session()
        except Exception as error:
            # Do not print exception text: third-party errors can contain the token URL.
            print('USB reconnect: ' + type(error).__name__, flush=True)
        for _ in range(20):
            if not alive():
                break
            time.sleep(0.1)
finally:
    kernel.CloseHandle(parent)
