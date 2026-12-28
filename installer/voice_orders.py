"""Offline push-to-talk orders for the local listen server. F9 captures at most four seconds."""

import argparse
import ctypes
from ctypes import wintypes
import os
import re
import time
import wave

RATE = 16000
MAX_SECONDS = 4
MAX_ASR_SECONDS = 8  # "small" on 2 CPU threads needs ~5.5 s with language detection; older results are dropped
# Biases Whisper to the command vocabulary ("Go away" -> "Go A", "Echo round" -> "Eco round"); orders still need an exact match.
PROMPT = ("Go A. Go B. Rush A. Rush B. Go mid. Go default. Eco round. Force buy. Throw flash. Throw smoke. "
          "Auf A. Auf B. In die Mitte. Standard spielen. Eco Runde. Force kaufen. Flash werfen. Smoke werfen.")
LANGUAGE = os.environ.get("HUMANBOTS_VOICE_LANG", "").strip().lower()
if LANGUAGE not in ("en", "de"):
    LANGUAGE = ""  # auto-detect DE/EN; "en" or "de" is ~2.3 s faster
PHRASES = {
    "go a": "a", "go to a": "a", "auf a": "a",
    "go b": "b", "go to b": "b", "auf b": "b", "auf beh": "b",
    "rush a": "rush a", "rush b": "rush b",
    "go mid": "mid", "go middle": "mid", "in die mitte": "mid",
    "go default": "default", "standard spielen": "default",
    "eco round": "eco", "eco runde": "eco", "eko runde": "eco",
    "force buy": "force", "force kaufen": "force",
    "throw flash": "flash", "flash werfen": "flash",
    "throw smoke": "smoke", "smoke werfen": "smoke",
}


def parse_phrase(text):
    words = " ".join(re.findall(r"[^\W_]+", text.casefold()))
    return PHRASES.get(words)


def load_model():
    os.environ["HF_HUB_OFFLINE"] = "1"
    from faster_whisper import WhisperModel

    for size in ("small", "large-v3"):
        try:
            return WhisperModel(size, device="cpu", compute_type="int8",
                                cpu_threads=2, local_files_only=True)
        except (OSError, RuntimeError, ValueError):
            continue
    return None


def pcm_samples(data):
    import numpy as np
    return np.frombuffer(data[:len(data) // 2 * 2], dtype="<i2").astype(np.float32) / 32768


def recognize(model, audio):
    segments, _ = model.transcribe(audio, beam_size=2, temperature=0,
                                   condition_on_previous_text=False, vad_filter=True,
                                   initial_prompt=PROMPT, language=LANGUAGE or None)
    return parse_phrase(" ".join(segment.text for segment in segments
                                 if segment.no_speech_prob < .5 and segment.avg_logprob > -1))


class WaveFormat(ctypes.Structure):
    _fields_ = [("tag", wintypes.WORD), ("channels", wintypes.WORD),
                ("rate", wintypes.DWORD), ("bytes_per_second", wintypes.DWORD),
                ("block_align", wintypes.WORD), ("bits", wintypes.WORD),
                ("extra", wintypes.WORD)]


class WaveHeader(ctypes.Structure):
    _fields_ = [("data", ctypes.c_void_p), ("length", wintypes.DWORD),
                ("recorded", wintypes.DWORD), ("user", ctypes.c_size_t),
                ("flags", wintypes.DWORD), ("loops", wintypes.DWORD),
                ("next", ctypes.c_void_p), ("reserved", ctypes.c_size_t)]


def capture(winmm, key_held, foreground):
    """The mapper selects the default microphone. Audio stays in RAM."""
    handle = wintypes.HANDLE()
    fmt = WaveFormat(1, 1, RATE, RATE * 2, 2, 16, 0)
    if winmm.waveInOpen(ctypes.byref(handle), wintypes.UINT(-1), ctypes.byref(fmt), 0, 0, 0):
        raise OSError("default microphone unavailable")
    buffer = ctypes.create_string_buffer(RATE * 2 * MAX_SECONDS)
    header = WaveHeader(ctypes.addressof(buffer), len(buffer))
    size = ctypes.sizeof(header)
    prepared = False
    try:
        if winmm.waveInPrepareHeader(handle, ctypes.byref(header), size):
            raise OSError("could not prepare microphone")
        prepared = True
        if winmm.waveInAddBuffer(handle, ctypes.byref(header), size) or winmm.waveInStart(handle):
            raise OSError("could not start microphone")
        deadline = time.monotonic() + MAX_SECONDS
        while key_held() and foreground() and time.monotonic() < deadline:
            time.sleep(.015)
        winmm.waveInReset(handle)
        if key_held() or not foreground():
            return b""
        return buffer.raw[:header.recorded]
    finally:
        if prepared:
            winmm.waveInReset(handle)
            winmm.waveInUnprepareHeader(handle, ctypes.byref(header), size)
        winmm.waveInClose(handle)


def run(pid, session):
    winmm = ctypes.WinDLL("winmm")
    if not winmm.waveInGetNumDevs():
        return
    user = ctypes.WinDLL("user32")
    user.GetForegroundWindow.restype = wintypes.HWND
    user.GetAsyncKeyState.restype = wintypes.SHORT
    kernel = ctypes.WinDLL("kernel32")
    kernel.OpenProcess.restype = wintypes.HANDLE
    process = wintypes.HANDLE(kernel.OpenProcess(0x00100000, False, pid))
    if not process:
        return

    def foreground():
        owner = wintypes.DWORD()
        user.GetWindowThreadProcessId(wintypes.HWND(user.GetForegroundWindow()), ctypes.byref(owner))
        return owner.value == pid

    def key_held():
        return bool(user.GetAsyncKeyState(0x78) & 0x8000)  # VK_F9

    try:
        model = load_model()
        if model is None:
            return
        pressed = key_held()
        while kernel.WaitForSingleObject(process, 30) == 0x102:  # WAIT_TIMEOUT
            held = key_held()
            if held and not pressed and foreground():
                audio = capture(winmm, key_held, foreground)
                if len(audio) >= RATE // 2:
                    samples = pcm_samples(audio)
                    started = time.monotonic()
                    order = recognize(model, samples) or "?"
                    if time.monotonic() - started <= MAX_ASR_SECONDS and foreground():
                        try:
                            with open(r"\\.\pipe\humanbots-order-" + session, "wb", buffering=0) as pipe:
                                pipe.write(order.encode("ascii"))
                        except OSError:
                            pass
                held = key_held()
            pressed = held
    finally:
        kernel.CloseHandle(process)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pid", type=int)
    parser.add_argument("--session")
    parser.add_argument("--audio", help="Transcribe a mono 16 kHz PCM16 WAV file without opening a microphone")
    args = parser.parse_args()
    if args.audio:
        with wave.open(args.audio, "rb") as wav:
            if (wav.getnchannels(), wav.getframerate(), wav.getsampwidth()) != (1, RATE, 2):
                parser.error("--audio needs a mono 16 kHz PCM16 WAV file")
            audio = wav.readframes(RATE * MAX_SECONDS)
        model = load_model()
        if model is None:
            parser.exit(2, "No offline speech model available\n")
        print(recognize(model, pcm_samples(audio)) or "?")
    elif args.pid and re.fullmatch(r"[a-f0-9]{32}", args.session or ""):
        try:
            run(args.pid, args.session)
        except (ImportError, OSError):
            pass
    else:
        parser.error("supply --audio or both --pid and --session")


if __name__ == "__main__":
    main()
