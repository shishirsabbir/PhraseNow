"""Run a warm whisper.cpp model and submit audio over Windows loopback."""

from collections import deque
from contextlib import closing
from http.client import HTTPConnection, HTTPException
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
from threading import Event, Lock, Thread
from time import monotonic


LOCAL = Path(__file__).resolve().parent / ".local"
MODEL = LOCAL / "models" / "ggml-large-v3-turbo-q5_0.bin"
VAD = LOCAL / "models" / "ggml-silero-v6.2.0.bin"


class WhisperEngine:
    def __init__(self):
        self.backend = ""
        self._closed = Event()
        self._process_lock = Lock()
        self._process = None
        self._port = None
        self._prefix = None
        self._preferred_backend = "auto"

    def start(self, backend="auto"):
        self.backend = ""
        self._preferred_backend = backend
        if not MODEL.is_file() or not VAD.is_file():
            raise RuntimeError("Run setup_local.py to install the local speech models.")
        options = ("cuda", "cpu") if backend == "auto" else (backend,)
        failures = []
        for option in options:
            if self._closed.is_set():
                return
            try:
                self._start_backend(option)
                self.backend = option.upper()
                return
            except (OSError, RuntimeError) as error:
                self._stop_process()
                failures.append(str(error))
        raise RuntimeError("\n".join(failures))

    def _start_backend(self, backend):
        binary = LOCAL / backend / "whisper-server.exe"
        if not binary.is_file():
            raise RuntimeError(f"The {backend.upper()} runtime is missing. Run setup_local.py.")
        with socket.socket() as reservation:
            reservation.bind(("127.0.0.1", 0))
            self._port = reservation.getsockname()[1]
        self._prefix = "/" + secrets.token_hex(16)
        arguments = [
            str(binary), "--host", "127.0.0.1", "--port", str(self._port),
            "--request-path", self._prefix, "--model", str(MODEL), "--language", "en",
            "--threads", str(min(8, os.cpu_count() or 4)), "--no-timestamps",
            "--vad", "--vad-model", str(VAD), "--vad-min-speech-duration-ms", "150", "--suppress-nst",
        ]
        arguments += ["--no-gpu"] if backend == "cpu" else ["--flash-attn"]
        with self._process_lock:
            if self._closed.is_set():
                raise RuntimeError("Model startup was canceled.")
            process = self._process = subprocess.Popen(
                arguments, cwd=binary.parent, stdin=subprocess.DEVNULL,
                stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True,
                encoding="utf-8", errors="replace", creationflags=subprocess.CREATE_NO_WINDOW,
            )
        logs = deque(maxlen=12)
        gpu_loaded = Event()

        def read_logs():
            with process.stderr as stream:
                for line in stream:
                    # Model diagnostics are needed only until the engine is ready.
                    if self.backend:
                        continue
                    logs.append(line.rstrip())
                    if "using CUDA" in line:
                        gpu_loaded.set()

        Thread(target=read_logs, daemon=True).start()
        deadline = monotonic() + 90
        while not self._closed.wait(0.15) and monotonic() < deadline:
            if process.poll() is not None:
                detail = next((line for line in reversed(logs.copy()) if line), f"process exited with code {process.returncode}")
                raise RuntimeError(f"{backend.upper()} engine failed to load ({detail}).")
            try:
                status = self._request("GET", "/health", timeout=1)
            except OSError:
                continue
            if status == {"status": "ok"}:
                if backend == "cuda" and not gpu_loaded.wait(1):
                    raise RuntimeError("The CUDA runtime started without placing Whisper on the GPU.")
                return
        raise RuntimeError(f"{backend.upper()} model startup timed out or was canceled.")

    def _request(self, method, path, *, body=None, headers=None, timeout=180):
        with closing(HTTPConnection("127.0.0.1", self._port, timeout=timeout)) as connection:
            connection.request(method, self._prefix + path, body, headers or {})
            response = connection.getresponse()
            data = response.read()
            if path == "/health" and response.status == 503:
                return None
            if response.status != 200:
                raise RuntimeError(f"The local engine returned HTTP {response.status}.")
            return json.loads(data)

    def transcribe(self, wav):
        try:
            return self._transcribe(wav)
        except (OSError, HTTPException):
            process = self._process
            if self._closed.is_set() or (process is not None and process.poll() is None):
                raise
            backend = self._preferred_backend
            if backend == "auto" and self.backend == "CUDA":
                backend = "cpu"
            self._stop_process()
            self.start(backend)
            return self._transcribe(wav)

    def _transcribe(self, wav):
        boundary = "Whisper" + secrets.token_hex(16)
        body = b"".join((
            f'--{boundary}\r\nContent-Disposition: form-data; name="response_format"\r\n\r\njson\r\n'.encode(),
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="recording.wav"\r\n'.encode(),
            b"Content-Type: audio/wav\r\n\r\n", wav, f"\r\n--{boundary}--\r\n".encode(),
        ))
        result = self._request("POST", "/inference", body=body, headers={
            "Content-Type": f"multipart/form-data; boundary={boundary}",
        })
        text = " ".join(result["text"].split())
        return "" if text in ("[BLANK_AUDIO]", "[Silence]") else text

    def _stop_process(self):
        with self._process_lock:
            process, self._process = self._process, None
            if process is not None and process.poll() is None:
                process.kill()
                process.wait(timeout=5)

    def close(self):
        self._closed.set()
        self._stop_process()
