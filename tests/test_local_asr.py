import http.client
import importlib.util
import json
import pathlib
import threading
import unittest

SPEC = importlib.util.spec_from_file_location("local_asr", pathlib.Path(__file__).resolve().parents[1] / "scripts" / "local_asr.py")
ASR = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ASR)


class FakeRecognizer:
    def __init__(self):
        self.audio = []

    def transcribe(self, pcm):
        self.audio.append(pcm)
        return "测试中文"


class LocalAsrTests(unittest.TestCase):
    def test_audio_length_boundaries(self):
        self.assertEqual(ASR.validate_pcm_length("2"), 2)
        self.assertEqual(ASR.validate_pcm_length("960000"), ASR.MAX_PCM_BYTES)
        for value in (None, "", "0", "1", "-2", "+2", "2.0", " 2", "960001", "960002"):
            with self.subTest(value=value), self.assertRaises((ValueError, OverflowError)):
                ASR.validate_pcm_length(value)

    def test_sensevoice_tags_are_removed_without_damaging_chinese(self):
        self.assertEqual(ASR.clean_text("<|zh|><|NEUTRAL|><|Speech|><|withitn|> 你好，运哥。 "), "你好，运哥。")
        self.assertEqual(ASR.clean_text("中英 mixed <ordinary> text"), "中英 mixed <ordinary> text")

    def setUp(self):
        self.recognizer = FakeRecognizer()
        self.server = ASR.AsrServer(0, self.recognizer)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()

    def request(self, method, path, body=None, headers=None):
        connection = http.client.HTTPConnection("127.0.0.1", self.server.server_port, timeout=2)
        connection.request(method, path, body=body, headers=headers or {})
        response = connection.getresponse()
        result = response.status, dict(response.getheaders()), json.loads(response.read())
        connection.close()
        return result

    def test_health_and_valid_pcm(self):
        status, headers, value = self.request("GET", "/health")
        self.assertEqual(status, 200)
        self.assertTrue(value["ready"])
        self.assertEqual(value["model"], ASR.MODEL_NAME)
        self.assertNotIn("Access-Control-Allow-Origin", headers)
        status, _, value = self.request("POST", "/transcribe", b"\x01\x00", {"Content-Type": "application/octet-stream"})
        self.assertEqual((status, value), (200, {"text": "测试中文"}))
        self.assertEqual(self.recognizer.audio, [b"\x01\x00"])

    def test_host_and_origin_do_not_allow_browser_rebinding(self):
        for headers in ({"Host": "untrusted.example"}, {"Origin": "https://untrusted.example"}, {"Origin": "http://127.0.0.1:8765"}):
            with self.subTest(headers=headers):
                self.assertEqual(self.request("GET", "/health", headers=headers)[0], 403)
        self.assertEqual(self.recognizer.audio, [])

    def test_invalid_audio_is_rejected_before_inference(self):
        for payload in (b"", b"\x00", b"\x00" * 960002):
            with self.subTest(size=len(payload)):
                self.assertIn(self.request("POST", "/transcribe", payload, {"Content-Type": "application/octet-stream"})[0], (400, 413))
        self.assertEqual(self.request("POST", "/transcribe", b"{}", {"Content-Type": "application/json"})[0], 415)
        self.assertEqual(self.recognizer.audio, [])

    def test_unknown_paths_do_not_run_inference(self):
        self.assertEqual(self.request("POST", "/other", b"ok")[0], 404)
        self.assertEqual(self.recognizer.audio, [])


if __name__ == "__main__":
    unittest.main()
