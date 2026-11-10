"""Local Whisper speech-to-text server for the Unity voice pipeline (WhisperSpeechInput.cs).

Endpoints (127.0.0.1 only):
  GET  /health                       -> {"ok": true, "model": ..., "device": ...}
  POST /transcribe?prompt=..&language=en[&beam=1]   body: WAV (16-bit PCM, mono or stereo, any sample rate);
                                     beam=1 decodes greedily, faster, for live partial transcripts
                                     -> {"text": ..., "no_speech_prob": ..., "avg_logprob": ..., "duration": ..., "elapsed": ...}
  POST /shutdown

Engines: faster-whisper with int8 weights (default; about a third of the memory, several times faster on a CPU)
or the original openai-whisper (--engine openai, models in ~/.cache/whisper such as small.pt and medium.pt).
Audio is decoded here, so ffmpeg is not needed. Run: py whisper_server.py --model small.en
"""
import argparse
import io
import json
import os
import threading
import time
import urllib.parse
import wave
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import numpy as np

SAMPLE_RATE = 16000


def read_wav(data):
    """16-bit PCM WAV bytes -> mono float32 samples at 16 kHz."""
    with wave.open(io.BytesIO(data), "rb") as wav:
        channels, width, rate = wav.getnchannels(), wav.getsampwidth(), wav.getframerate()
        raw = wav.readframes(wav.getnframes())
    if width != 2:
        raise ValueError("expected 16-bit PCM WAV, got %d-byte samples" % width)
    audio = np.frombuffer(raw, dtype="<i2").astype(np.float32) / 32768.0
    if channels > 1:
        audio = audio.reshape(-1, channels).mean(axis=1)
    if rate != SAMPLE_RATE and len(audio) > 1:
        # Linear resampling is enough for recognition input.
        count = int(round(len(audio) * SAMPLE_RATE / rate))
        audio = np.interp(np.linspace(0, len(audio) - 1, count), np.arange(len(audio)), audio).astype(np.float32)
    return audio


class Recognizer:
    def __init__(self, engine, model_name, device, threads, beam):
        self.engine, self.device, self.model_name, self.beam = engine, device, model_name, beam
        started = time.time()
        if engine == "faster":
            from faster_whisper import WhisperModel
            self.model = WhisperModel(model_name, device=device, cpu_threads=threads,
                                      compute_type="int8" if device == "cpu" else "float16")
        else:
            import torch
            import whisper
            torch.set_num_threads(threads)
            self.model = whisper.load_model(model_name, device=device)
        self.lock = threading.Lock()
        # Warm up so the first real utterance is not slower than the rest.
        self.transcribe(np.zeros(SAMPLE_RATE, dtype=np.float32), "", "en")
        print("[whisper] %s %s loaded on %s with %d threads in %.1f s" % (engine, model_name, device, threads, time.time() - started), flush=True)

    def transcribe(self, audio, prompt, language, beam=None):
        # English-only models (*.en) must not be given a language.
        language = None if self.model_name.endswith(".en") else (language or None)
        with self.lock:
            if self.engine == "faster":
                parts, _ = self.model.transcribe(
                    audio, language=language, initial_prompt=prompt or None,   # biases spelling toward the task vocabulary
                    beam_size=beam or self.beam, temperature=0.0, condition_on_previous_text=False, without_timestamps=True)
                segments = [{"text": p.text, "no_speech_prob": p.no_speech_prob, "avg_logprob": p.avg_logprob} for p in parts]
                text = "".join(s["text"] for s in segments)
            else:
                result = self.model.transcribe(
                    audio, language=language, initial_prompt=prompt or None, temperature=0.0,
                    condition_on_previous_text=False, without_timestamps=True, fp16=self.device == "cuda")
                segments, text = result.get("segments") or [], result.get("text") or ""
        return {
            "text": text.strip(),
            "no_speech_prob": max((s.get("no_speech_prob", 0.0) for s in segments), default=1.0),
            "avg_logprob": float(np.mean([s.get("avg_logprob", 0.0) for s in segments])) if segments else -10.0,
        }


def make_handler(recognizer, server_holder):
    class Handler(BaseHTTPRequestHandler):
        def _reply(self, status, payload):
            body = json.dumps(payload).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            if self.path.startswith("/health"):
                self._reply(200, {"ok": True, "engine": recognizer.engine, "model": recognizer.model_name, "device": recognizer.device})
            else:
                self._reply(404, {"error": "unknown path"})

        def do_POST(self):
            url = urllib.parse.urlparse(self.path)
            if url.path == "/shutdown":
                self._reply(200, {"ok": True})
                threading.Thread(target=server_holder[0].shutdown, daemon=True).start()
                return
            if url.path != "/transcribe":
                self._reply(404, {"error": "unknown path"})
                return
            try:
                query = urllib.parse.parse_qs(url.query)
                length = int(self.headers.get("Content-Length", "0"))
                audio = read_wav(self.rfile.read(length))
                started = time.time()
                beam = int(query.get("beam", ["0"])[0]) or None
                result = recognizer.transcribe(audio, query.get("prompt", [""])[0], query.get("language", ["en"])[0], beam)
                result["duration"] = round(len(audio) / SAMPLE_RATE, 2)
                result["elapsed"] = round(time.time() - started, 2)
                print("[whisper] %.1fs audio -> %.2fs: %s" % (result["duration"], result["elapsed"], result["text"]), flush=True)
                self._reply(200, result)
            except Exception as exception:  # report bad input instead of dropping the connection
                self._reply(400, {"error": str(exception)})

        def log_message(self, format, *args):  # keep the console to recognition results only
            pass

    return Handler


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--engine", choices=["faster", "openai"], default="faster")
    parser.add_argument("--model", default="small.en",
                        help="tiny.en/base.en/small.en/medium.en/large-v3-turbo (faster-whisper downloads it once)")
    parser.add_argument("--port", type=int, default=8970)
    parser.add_argument("--device", default="cpu", help="cpu (int8) or cuda")
    parser.add_argument("--beam", type=int, default=5, help="beam search width; 1 = greedy, faster")
    parser.add_argument("--threads", type=int, default=max(4, (os.cpu_count() or 8) // 2),
                        help="CPU threads; half the cores leaves room for Unity")
    args = parser.parse_args()
    recognizer = Recognizer(args.engine, args.model, args.device, args.threads, args.beam)
    holder = []
    server = ThreadingHTTPServer(("127.0.0.1", args.port), make_handler(recognizer, holder))
    holder.append(server)
    print("[whisper] listening on http://127.0.0.1:%d" % args.port, flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
