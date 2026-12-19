"""Write Wi-Fi settings through USB. Secrets arrive only through stdin."""
import json
import sys
import time
import serial
from usb_protocol import Decoder, packet


def provision(config):
    port = config.pop('serialPort')
    if not isinstance(port, str) or not port.startswith('COM') or not port[3:].isdigit():
        raise ValueError('Invalid port')
    config['type'] = 'wifi.configure'
    body = json.dumps(config, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
    if len(body) > 1024:
        raise ValueError('Configuration too large')
    connection = serial.Serial(port=None, baudrate=921600, timeout=0.1, write_timeout=2)
    connection.dtr = False
    connection.rts = False
    connection.port = port
    with connection:
        connection.reset_input_buffer()
        connection.write(packet(body))
        decoder = Decoder()
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            for payload in decoder.feed(connection.read(max(1, min(connection.in_waiting, 4096)))):
                try:
                    message = json.loads(payload)
                except (ValueError, UnicodeError):
                    continue
                if isinstance(message, dict) and message.get('type') == 'wifi.configured':
                    return message.get('status') == 'saved'
        return False


if __name__ == '__main__':
    try:
        saved = provision(json.loads(sys.stdin.readline()))
        print('saved' if saved else 'not_confirmed', flush=True)
        sys.exit(0 if saved else 1)
    except Exception as error:
        # Never output raw serial/configuration exceptions that could include secrets.
        print('failed:' + type(error).__name__, flush=True)
        sys.exit(1)
