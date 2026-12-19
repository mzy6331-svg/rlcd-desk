"""Capture a bounded serial diagnostic session; default does not reset the board."""
import argparse
from pathlib import Path
import time
import serial

parser = argparse.ArgumentParser()
parser.add_argument('--port', required=True)
parser.add_argument('--seconds', type=int, default=30)
parser.add_argument('--output', required=True)
parser.add_argument('--reset', action='store_true')
args = parser.parse_args()
if not 1 <= args.seconds <= 600:
    parser.error('--seconds must be 1..600')
with serial.Serial(port=None, baudrate=115200, timeout=0.25) as connection:
    connection.dtr = False
    connection.rts = False
    connection.port = args.port
    connection.open()
    if args.reset:
        from esptool.reset import HardReset
        HardReset(connection, uses_usb=True)()
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    end = time.monotonic() + args.seconds
    with output.open('wb') as file:
        while time.monotonic() < end:
            data = connection.read(max(1, connection.in_waiting))
            if data:
                file.write(data)
                file.flush()
print(f'Serial capture saved: {output}')
