import importlib.util
import json
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
from usb_protocol import Decoder, packet
spec = importlib.util.spec_from_file_location('provision', Path(__file__).resolve().parents[1] / 'scripts/Provision-Wifi.py')
provision = importlib.util.module_from_spec(spec)
spec.loader.exec_module(provision)


class SerialFixture:
    def __init__(self, response):
        self.response = bytearray(response)
        self.written = b''
        self.closed = False
    def __enter__(self): return self
    def __exit__(self, *args): self.closed = True
    def reset_input_buffer(self): pass
    @property
    def in_waiting(self): return min(7, len(self.response))
    def write(self, data): self.written += data; return len(data)
    def read(self, length):
        chunk = self.response[:length]; del self.response[:length]; return bytes(chunk)


class WifiProvisionTests(unittest.TestCase):
    def config(self):
        return dict(serialPort='COM3', ssid='测试网络', password='本地测试密码', host='192.168.1.2', port=8765, token='a' * 48)
    def test_unicode_credentials_and_fragmented_confirmation(self):
        serial = SerialFixture(b'ROM boot\r\n' + packet(b'{"type":"heartbeat"}') + packet(b'{"type":"wifi.configured","status":"saved"}'))
        with patch.object(provision.serial, 'Serial', return_value=serial):
            self.assertTrue(provision.provision(self.config()))
        sent = json.loads(Decoder().feed(serial.written)[0])
        self.assertEqual(sent['ssid'], '测试网络')
        self.assertEqual(sent['password'], '本地测试密码')
        self.assertEqual(sent['type'], 'wifi.configure')
        self.assertNotIn('serialPort', sent)
        self.assertTrue(serial.closed)
    def test_rejected_storage_does_not_report_success(self):
        serial = SerialFixture(packet(b'{"type":"wifi.configured","status":"storage_error"}'))
        with patch.object(provision.serial, 'Serial', return_value=serial):
            self.assertFalse(provision.provision(self.config()))


if __name__ == '__main__': unittest.main()
