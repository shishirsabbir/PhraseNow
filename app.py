"""Windows desktop dictation and a file-based smoke-test entry point."""

import argparse
import io
from pathlib import Path
from queue import Empty, SimpleQueue
from threading import Thread
from time import monotonic
import tkinter as tk
import wave

import sounddevice as sd

from engine import WhisperEngine
from windows_input import PushToTalk, focused_editor, modifiers_held, send_text


BACKGROUND = "#111820"
PANEL = "#1B2630"
TEXT = "#F2F7F8"
MUTED = "#B2C3CB"
ACCENT = "#8EF0CB"
MAX_SECONDS = 120


class Recording:
    def __init__(self):
        self.buffer = bytearray()
        wasapi = next((api for api in sd.query_hostapis() if api["name"] == "Windows WASAPI"), None)
        device = wasapi["default_input_device"] if wasapi and wasapi["default_input_device"] >= 0 else None
        self.stream = sd.RawInputStream(device=device, channels=1, dtype="int16", latency="low", callback=self._receive)
        self.sample_rate = int(self.stream.samplerate)
        try:
            self.stream.start()
        except (sd.PortAudioError, OSError):
            self.stream.close()
            raise

    def _receive(self, samples, frames, timestamp, status):
        self.buffer.extend(samples)

    def finish(self):
        try:
            self.stream.stop()
        finally:
            self.stream.close()
        if len(self.buffer) < self.sample_rate * 2 * 0.15:
            return None
        output = io.BytesIO()
        with wave.open(output, "wb") as audio:
            audio.setparams((1, 2, self.sample_rate, 0, "NONE", ""))
            audio.writeframes(self.buffer)
        return output.getvalue()


class DictationApp:
    def __init__(self, root, backend):
        self.root = root
        self.engine = WhisperEngine()
        self.events = SimpleQueue()
        self.recording = None
        self.record_limit = None
        self.source = None
        self.editor = None
        self.transcript = ""
        self.state = "loading"
        self.backend = backend

        root.title("PhraseNow")
        root.geometry("560x400")
        root.minsize(500, 360)
        root.configure(bg=BACKGROUND)
        root.protocol("WM_DELETE_WINDOW", self.close)

        frame = tk.Frame(root, bg=BACKGROUND, padx=26, pady=22)
        frame.pack(fill="both", expand=True)
        self.label(frame, "PhraseNow", size=25, strong=True).pack(anchor="w")
        self.label(frame, "English speech to text · Runs on this PC", MUTED).pack(anchor="w", pady=(3, 16))

        control = tk.Frame(frame, bg=PANEL, padx=14, pady=12)
        control.pack(fill="x")
        self.record_button = tk.Button(control, text="Record", command=self.toggle_record, bg=ACCENT,
                                       fg=BACKGROUND, activebackground="#BAF8E1", relief="flat",
                                       padx=13, pady=6, state="disabled", font=("Segoe UI", 10, "bold"))
        self.record_button.pack(side="right")
        self.label(control, "Ctrl + Alt + Space", ACCENT, 12, strong=True, bg=PANEL).pack(anchor="w")
        self.label(control, "Hold to dictate into the app you’re using.", MUTED, bg=PANEL).pack(anchor="w")

        heading = tk.Frame(frame, bg=BACKGROUND)
        heading.pack(fill="x", pady=(15, 6))
        self.label(heading, "Latest transcript", strong=True).pack(side="left")
        self.copy_button = tk.Button(heading, text="Copy", state="disabled", command=self.copy,
                                     bg=PANEL, fg=TEXT, activebackground="#283B47", activeforeground=TEXT,
                                     relief="flat", padx=10, font=("Segoe UI", 10))
        self.copy_button.pack(side="right")

        transcript_frame = tk.Frame(frame, bg=PANEL)
        transcript_frame.pack(fill="both", expand=True)
        scrollbar = tk.Scrollbar(transcript_frame)
        scrollbar.pack(side="right", fill="y")
        self.preview = tk.Text(transcript_frame, height=4, wrap="word", state="disabled", bg=PANEL,
                               fg=TEXT, selectbackground="#3D6C62", relief="flat", padx=12, pady=9,
                               font=("Segoe UI", 12), yscrollcommand=scrollbar.set)
        self.preview.pack(side="left", fill="both", expand=True)
        scrollbar.configure(command=self.preview.yview)

        self.status = tk.StringVar(value="Loading the local speech model…")
        status = self.label(frame, self.status, MUTED, size=10, wrap=490)
        status.pack(anchor="w", pady=(10, 0))
        frame.bind("<Configure>", lambda event: status.configure(wraplength=max(300, event.width - 52)))

        try:
            self.hotkey = PushToTalk(self.events)
        except OSError:
            self.hotkey = None
        self.run_in_worker("ready", self.start_engine)
        root.after(15, self.read_events)

    @staticmethod
    def label(parent, text, color=TEXT, size=11, *, strong=False, bg=BACKGROUND, wrap=0):
        content = {"textvariable": text} if isinstance(text, tk.Variable) else {"text": text}
        return tk.Label(parent, **content, bg=bg, fg=color, font=("Segoe UI", size, "bold" if strong else "normal"),
                        anchor="w", justify="left", wraplength=wrap)

    def start_engine(self):
        self.engine.start(self.backend)
        return self.engine.backend

    def run_in_worker(self, event, operation):
        def run():
            try:
                self.events.put((event, operation()))
            except Exception as error:
                self.events.put(("startup_error" if event == "ready" else "error", str(error)))

        Thread(target=run, daemon=True).start()

    def set_state(self, state, message):
        self.state = state
        self.status.set(message)
        if self.hotkey:
            self.hotkey.enabled = state == "ready"
        self.record_button.configure(text="Stop" if state == "recording" else "Record",
                                     state="normal" if state in ("ready", "recording") else "disabled")

    def toggle_record(self):
        if self.state == "recording":
            self.stop_recording()
        elif self.state == "ready":
            self.start_recording("button", None)

    def start_recording(self, source, editor):
        if self.state != "ready":
            return
        try:
            self.recording = Recording()
        except (sd.PortAudioError, OSError) as error:
            self.status.set(f"Cannot open the default microphone. Check Windows microphone access. {error}")
            return
        self.source, self.editor = source, editor
        self.set_state("recording", "Listening… Release Space to stop." if source == "hotkey" else "Listening… Click Stop to transcribe.")
        self.record_limit = self.root.after(MAX_SECONDS * 1000, self.stop_recording)

    def stop_recording(self):
        if self.state != "recording":
            return
        self.root.after_cancel(self.record_limit)
        self.record_limit = None
        recording, self.recording = self.recording, None
        self.set_state("transcribing", "Transcribing on this PC…")

        def transcribe_recording():
            wav = recording.finish()
            return self.engine.transcribe(wav) if wav else ""

        self.run_in_worker("transcript", transcribe_recording)

    def show_transcript(self, text):
        if not text:
            self.set_state("ready", "No speech detected. Try again when you’re ready.")
            return
        self.transcript = text
        self.preview.configure(state="normal")
        self.preview.delete("1.0", "end")
        self.preview.insert("1.0", text)
        self.preview.configure(state="disabled")
        self.copy_button.configure(state="normal")
        if self.source == "button":
            self.set_state("ready", "Transcript ready to copy.")
        else:
            self.insert_transcript(text, monotonic() + 1.5)

    def insert_transcript(self, text, deadline):
        if self.editor is None or focused_editor() != self.editor:
            self.set_state("ready", "Focus changed. The transcript is ready to copy.")
        elif modifiers_held():
            if monotonic() < deadline:
                self.status.set("Release the shortcut keys to insert your transcript.")
                self.root.after(25, self.insert_transcript, text, deadline)
            else:
                self.set_state("ready", "The transcript is ready to copy.")
        elif send_text(text):
            self.set_state("ready", f"Transcript sent · {self.engine.backend}")
        else:
            self.set_state("ready", "Windows blocked text insertion. The transcript is ready to copy.")

    def copy(self):
        self.root.clipboard_clear()
        self.root.clipboard_append(self.transcript)
        if self.state == "ready":
            self.status.set("Transcript copied.")

    def read_events(self):
        while True:
            try:
                event, value = self.events.get_nowait()
            except Empty:
                break
            if event == "start":
                self.start_recording("hotkey", value)
            elif event == "stop" and self.source == "hotkey":
                self.stop_recording()
            elif event == "ready":
                shortcut_status = "" if self.hotkey else " · Global shortcut unavailable"
                self.set_state("ready", f"Ready · {value} · Offline{shortcut_status}")
            elif event == "transcript":
                self.show_transcript(value)
            elif event == "startup_error":
                self.set_state("failed", value)
            elif event == "error":
                self.set_state("ready", f"Couldn’t transcribe. {value}")
        self.root.after(15, self.read_events)

    def close(self):
        if self.hotkey:
            self.hotkey.close()
        if self.recording:
            self.recording.stream.close()
        self.engine.close()
        self.root.destroy()


def main():
    args = argparse.ArgumentParser(description="Offline English speech recognition on Windows")
    args.add_argument("--backend", choices=("auto", "cuda", "cpu"), default="auto")
    args.add_argument("--transcribe", type=Path, metavar="FILE", help="Transcribe a WAV file to stdout")
    options = args.parse_args()
    if options.transcribe:
        engine = WhisperEngine()
        try:
            engine.start(options.backend)
            print(engine.transcribe(options.transcribe.read_bytes()))
        finally:
            engine.close()
        return
    root = tk.Tk()
    DictationApp(root, options.backend)
    root.mainloop()


if __name__ == "__main__":
    main()
