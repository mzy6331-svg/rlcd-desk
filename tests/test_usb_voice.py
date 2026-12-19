import json
import struct
import sys
import unittest
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
from usb_voice import VoiceOutput

def pcm(stream, size): return b'DESK\x01\x02\0\0' + struct.pack('<I', stream) + bytes(size)

class VoiceOutputTests(unittest.TestCase):
    def test_continuation_only_survives_for_current_answer(self):
        voice = VoiceOutput(); voice.control(dict(type='voice.output', streamId=7)); voice.take()
        for followup in (True, False):
            voice.control(dict(type='voice.audioEnd', streamId=7, continueListening=followup))
            self.assertIs(json.loads(voice.take()[1])['continueListening'], followup)
        voice.interrupt()
        voice.control(dict(type='voice.audioEnd', streamId=7, continueListening=True))
        self.assertIsNone(voice.take())
    def test_wake_toggle_is_forwarded_without_canceling_audio(self):
        voice = VoiceOutput(); voice.control(dict(type='voice.output', streamId=7)); voice.audio(pcm(7, 400))
        self.assertFalse(voice.control(dict(type='device.wake', enabled=True)))
        self.assertEqual(voice.stream_id, 7); self.assertEqual(voice.bytes, 400)
        voice.take(); voice.take()
        self.assertEqual(json.loads(voice.take()[1]), dict(type='device.wake', enabled=True))
    def test_volume_command_does_not_cancel_audio(self):
        voice = VoiceOutput(); voice.control(dict(type='voice.output', streamId=7)); voice.audio(pcm(7, 400))
        self.assertFalse(voice.control(dict(type='device.volume', streamId=0, value=30, requestId='a'*32)))
        self.assertEqual(voice.stream_id, 7); self.assertEqual(voice.bytes, 400)
        voice.take(); voice.take()
        self.assertEqual(json.loads(voice.take()[1])['value'], 30)
    def test_split_preserves_order_and_end_marker(self):
        voice = VoiceOutput()
        voice.control(dict(type='voice.output', streamId=7))
        voice.audio(pcm(7, 10000))
        voice.control(dict(type='voice.audioEnd', streamId=7))
        self.assertEqual(json.loads(voice.take()[1])['type'], 'voice.output')
        self.assertEqual([len(voice.take()[1]) for _ in range(3)], [4108, 4108, 1820])
        self.assertEqual(json.loads(voice.take()[1])['type'], 'voice.audioEnd')
        self.assertEqual(voice.bytes, 0)
    def test_interrupt_discards_old_audio_and_end(self):
        voice = VoiceOutput(); voice.control(dict(type='voice.output', streamId=7)); voice.audio(pcm(7, 4000))
        voice.interrupt(); voice.audio(pcm(7, 2000)); voice.control(dict(type='voice.audioEnd', streamId=7))
        self.assertIsNone(voice.take())
        voice.control(dict(type='voice.output', streamId=8)); voice.audio(pcm(7, 4000)); voice.audio(pcm(8, 2000))
        voice.control(dict(type='voice.cancelled', streamId=7))
        self.assertEqual(voice.stream_id, 8); self.assertEqual(voice.bytes, 2000)
    def test_current_cancel_clears_buffer(self):
        voice = VoiceOutput(); voice.control(dict(type='voice.output', streamId=7)); voice.audio(pcm(7, 4000))
        self.assertTrue(voice.control(dict(type='voice.cancelled', streamId=7)))
        self.assertEqual(voice.bytes, 0)
        self.assertEqual(json.loads(voice.take()[1])['type'], 'voice.cancelled')
        self.assertIsNone(voice.take())
    def test_malformed_audio_and_bound(self):
        voice = VoiceOutput(); voice.control(dict(type='voice.output', streamId=7)); voice.take()
        voice.audio(pcm(7, 3)); self.assertIsNone(voice.take())
        with self.assertRaises(BufferError): voice.audio(pcm(7, 256 * 1024 + 2))
        self.assertEqual(voice.bytes, 0)

if __name__ == '__main__': unittest.main()
