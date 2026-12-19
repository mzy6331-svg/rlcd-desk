import sys
import unittest
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'scripts'))
from usb_protocol import Decoder, packet

class UsbFramingTests(unittest.TestCase):
    def test_every_split_and_coalescing(self):
        payload = b'{"type":"heartbeat"}'
        encoded = packet(payload)
        for i in range(len(encoded) + 1):
            decoder = Decoder()
            self.assertEqual(decoder.feed(encoded[:i]) + decoder.feed(encoded[i:]), [payload])
        self.assertEqual(Decoder().feed(encoded * 3), [payload] * 3)

    def test_boot_logs_corruption_and_resync(self):
        bad = bytearray(packet(b'broken'))
        bad[-1] ^= 1
        good = packet(b'good')
        self.assertEqual(Decoder().feed(b'boot log\r\n' + bad + good), [b'good'])

    def test_oversized_header_and_garbage_stay_bounded(self):
        decoder = Decoder()
        self.assertEqual(decoder.feed(b'RLC1\xff\xff\xff\xff0000' + packet(b'ok')), [b'ok'])
        decoder.feed(b'x' * 100000)
        self.assertLessEqual(len(decoder.buffer), 3)

    def test_full_screen_with_fragmented_usb_reads(self):
        body = b'DESK\x01\x01\0\0\x01\0\0\0' + bytes(range(250)) * 60
        encoded = packet(body)
        decoder = Decoder()
        result = []
        for i in range(0, len(encoded), 64):
            result.extend(decoder.feed(encoded[i:i+64]))
        self.assertEqual(result, [body])

if __name__ == '__main__':
    unittest.main()
