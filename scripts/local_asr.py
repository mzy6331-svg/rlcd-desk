"""Loopback-only, offline SenseVoice recognition. Audio lives in memory only."""

import argparse
import json
import re
import socket
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

MAX_PCM_BYTES = 16000 * 2 * 30
MODEL_NAME = "SenseVoiceSmall-int8"


def validate_pcm_length(value):
    if value is None or not re.fullmatch(r"[0-9]+", value):
        raise ValueError("Content-Length is required.")
    size = int(value)
    if size > MAX_PCM_BYTES:
        raise OverflowError("Audio must be at most 30 seconds.")
    if size == 0 or size % 2:
        raise ValueError("Audio must contain complete 16-bit PCM samples.")
    return size


def clean_text(value):
    return re.sub(r"<\|[^<>|]{1,80}\|>", "", value).strip()


class Recognizer:
    def __init__(self, model_directory):
        import numpy as np
        import sherpa_onnx

        directory = Path(model_directory).resolve()
        self.np = np
        self.engine = sherpa_onnx.OfflineRecognizer.from_sense_voice(
            model=str(directory / "model.int8.onnx"),
            tokens=str(directory / "tokens.txt"),
            num_threads=4,
            use_itn=True,
            debug=False,
            language="auto",
            provider="cpu",
        )
        self.lock = threading.Lock()

    def transcribe(self, pcm):
        # Less than 10 ms cannot form a useful utterance and can upset native feature extraction.
        if len(pcm) < 320:
            return ""
        samples = self.np.frombuffer(pcm, dtype="<i2").astype(self.np.float32) / 32768.0
        if not samples.any():
            return ""
        if not self.lock.acquire(timeout=15):
            raise TimeoutError("Recognizer is busy.")
        try:
            stream = self.engine.create_stream()
            stream.accept_waveform(16000, samples)
            self.engine.decode_stream(stream)
            return clean_text(stream.result.text)
        finally:
            self.lock.release()


class AsrServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, port, recognizer):
        self.recognizer = recognizer
        super().__init__(("127.0.0.1", port), AsrHandler)


class AsrHandler(BaseHTTPRequestHandler):
    server_version = "RLCD-Local-ASR"

    def setup(self):
        super().setup()
        self.connection.settimeout(15)

    def log_message(self, *_args):
        # Never log recorded audio, transcript text, request headers or raw errors.
        pass

    def respond(self, status, body):
        payload = json.dumps(body, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(payload)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Connection", "close")
        self.end_headers()
        self.close_connection = True
        self.wfile.write(payload)

    def access_allowed(self):
        hosts = self.headers.get_all("Host", [])
        port = self.server.server_port
        if len(hosts) != 1 or hosts[0] not in (f"127.0.0.1:{port}", f"localhost:{port}"):
            self.respond(403, {"error": "Only the local assistant can access this service."})
            return False
        origins = self.headers.get_all("Origin", [])
        if origins and (len(origins) != 1 or origins[0] != "http://" + hosts[0]):
            self.respond(403, {"error": "Cross-origin requests are not allowed."})
            return False
        return True

    def do_GET(self):
        if not self.access_allowed():
            return
        if self.path == "/health":
            self.respond(200, {"ready": True, "model": MODEL_NAME})
        else:
            self.respond(404, {"error": "Not found."})

    def do_POST(self):
        if not self.access_allowed():
            return
        if self.path != "/transcribe":
            self.respond(404, {"error": "Not found."})
            return
        content_type = self.headers.get_all("Content-Type", [])
        if len(content_type) != 1 or content_type[0].lower() != "application/octet-stream":
            self.respond(415, {"error": "Use application/octet-stream with 16 kHz mono PCM16LE."})
            return
        lengths = self.headers.get_all("Content-Length", [])
        if len(lengths) != 1 or self.headers.get("Transfer-Encoding") or self.headers.get("Content-Encoding"):
            self.respond(400, {"error": "One Content-Length and unencoded audio are required."})
            return
        try:
            size = validate_pcm_length(lengths[0])
        except OverflowError as error:
            self.respond(413, {"error": str(error)})
            return
        except ValueError as error:
            self.respond(400, {"error": str(error)})
            return
        try:
            pcm = self.rfile.read(size)
            if len(pcm) != size:
                self.respond(400, {"error": "Audio request was incomplete."})
                return
            text = self.server.recognizer.transcribe(pcm)
            if not isinstance(text, str) or len(text) > 6000:
                raise ValueError("Invalid recognition result.")
            self.respond(200, {"text": text})
        except TimeoutError:
            self.respond(503, {"error": "Local recognizer is busy; please retry."})
        except (socket.timeout, ConnectionError, BrokenPipeError):
            self.close_connection = True
        except Exception:
            # Native exceptions can contain audio/transcript data; do not echo them.
            self.respond(500, {"error": "Local recognition failed; please retry."})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model-dir", required=True)
    parser.add_argument("--port", type=int, default=8766)
    args = parser.parse_args()
    if not 1024 <= args.port <= 65535:
        parser.error("port must be between 1024 and 65535")
    recognizer = Recognizer(args.model_dir)
    with AsrServer(args.port, recognizer) as server:
        print(json.dumps({"ready": True, "model": MODEL_NAME, "port": server.server_port}), flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
