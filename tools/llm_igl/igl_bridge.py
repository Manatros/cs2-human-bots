#!/usr/bin/env python3
"""Optional Local-LLM IGL & Voice Bridge for CS2 HumanBots v1.3+.

Runs strictly opt-in alongside a CS2 offline sandbox or dedicated server when
`humanbots_igl_mode external` is enabled in-game.

Architecture (Cortex / Reflex split):
- This bridge NEVER touches 64 Hz aim, movement, or mouse inputs.
- It watches `igl_state.json` written by HumanBotsPlugin during freeze-time and
  major mid-round events (first kill, bomb plant) (~0.2 Hz).
- It sends a compact JSON snapshot to a local Ollama server
  (http://127.0.0.1:11434/api/chat) or any OpenAI-compatible local endpoint,
  validates the returned JSON against an allowlist of HumanBots macro tactics
  and site calls, and atomically writes `igl_order.json`.
- If the LLM is slow, offline, or returns invalid JSON, HumanBots silently falls
  back to its built-in deterministic C# UCB1 bandit with zero stutter.
- Optional Piper TTS hook: when `--piper-exe` and `--piper-model` are provided,
  synthesizes the IGL's short callout to a local WAV file (or plays locally via
  PowerShell/aplay if `--play-local` is set) without touching Steam files.

License: MIT (Manatros / cs2-human-bots)
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

try:
    import winsound  # type: ignore
except ImportError:  # pragma: no cover - non-Windows
    winsound = None

MAX_STATE_BYTES = 64 * 1024

T_STRATS = {
    "Default",
    "Fast_Exec",
    "Slow_Contact",
    "Split_Mid",
    "Aggro_Rush",
    "Fake_Hit",
    "Lurk_Split",
    "Late_Exec",
}
CT_STRATS = {
    "Standard_Hold",
    "Passive_Retake",
    "Aggro_Info",
    "Heavy_Anchor",
    "Gamble_Stack",
    "Anti_Eco_Long",
    "Double_Aggro",
}
VALID_SITES = {"A", "B", "Mid", ""}
VALID_BUYS = {"auto", "eco", "force", "full", "save"}

SYSTEM_PROMPT = """You are a concise Counter-Strike 2 In-Game Leader (IGL).
Given the current round state as JSON, respond with ONLY a single valid JSON object (no markdown, no explanation) matching this exact schema:
{
  "tactic": "<one allowed tactic for the side>",
  "site": "A" | "B" | "Mid" | "",
  "buy": "auto" | "eco" | "force" | "full" | "save",
  "callout": "<short human CS2 team callout, max 60 chars>"
}
Rules:
- For T side, tactic MUST be one of: Default, Fast_Exec, Slow_Contact, Split_Mid, Aggro_Rush, Fake_Hit, Lurk_Split, Late_Exec.
- For CT side, tactic MUST be one of: Standard_Hold, Passive_Retake, Aggro_Info, Heavy_Anchor, Gamble_Stack, Anti_Eco_Long, Double_Aggro.
- Respect team economy (do not call full buy when broke; consider Gamble_Stack or Aggro_Rush on ecos).
- Keep callout brief and natural like a real CS2 player ("default mid control, then split A", "eco stack B, play close").
"""


def _extract_json_object(text: str) -> dict[str, Any] | None:
    text = text.strip()
    if text.startswith("```"):
        lines = [ln for ln in text.splitlines() if not ln.strip().startswith("```")]
        text = "\n".join(lines).strip()
    start = text.find("{")
    end = text.rfind("}")
    if start < 0 or end <= start:
        return None
    try:
        obj = json.loads(text[start : end + 1])
        return obj if isinstance(obj, dict) else None
    except json.JSONDecodeError:
        return None


def validate_order(raw: dict[str, Any] | None, side: str, round_num: int) -> dict[str, Any] | None:
    """Validate and sanitize an LLM IGL response against strict HumanBots allowlists."""
    if not isinstance(raw, dict):
        return None
    is_ct = side.upper() == "CT"
    allowed = CT_STRATS if is_ct else T_STRATS
    tactic = str(raw.get("tactic", "")).strip()
    if tactic not in allowed:
        return None
    site = str(raw.get("site", "")).strip()
    if site.lower() == "a":
        site = "A"
    elif site.lower() == "b":
        site = "B"
    elif site.lower() == "mid":
        site = "Mid"
    elif site not in VALID_SITES:
        site = ""
    buy = str(raw.get("buy", "auto")).strip().lower()
    if buy not in VALID_BUYS:
        buy = "auto"
    callout = " ".join(str(raw.get("callout", "")).strip().split())[:64]
    # Strip control characters and quotes/semicolons for safety.
    callout = "".join(ch for ch in callout if 32 <= ord(ch) < 127 and ch not in '";\\')
    return {
        "round": int(round_num),
        "side": "CT" if is_ct else "T",
        "tactic": tactic,
        "site": site,
        "buy": buy,
        "callout": callout,
        "generated_at": round(time.time(), 2),
    }


def query_ollama(endpoint: str, model: str, state: dict[str, Any], timeout: float) -> dict[str, Any] | None:
    payload = {
        "model": model,
        "stream": False,
        "format": "json",
        "options": {"temperature": 0.35, "num_predict": 140},
        "messages": [
            {"role": "system", "content": SYSTEM_PROMPT},
            {"role": "user", "content": json.dumps(state, separators=(",", ":"))},
        ],
    }
    req = urllib.request.Request(
        endpoint.rstrip("/") + "/api/chat",
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            body = json.loads(resp.read().decode("utf-8"))
        content = body.get("message", {}).get("content", "")
        return _extract_json_object(content)
    except (urllib.error.URLError, TimeoutError, json.JSONDecodeError, OSError):
        return None


def query_openai_compat(
    endpoint: str, model: str, state: dict[str, Any], timeout: float, api_key: str
) -> dict[str, Any] | None:
    payload = {
        "model": model,
        "temperature": 0.35,
        "max_tokens": 140,
        "messages": [
            {"role": "system", "content": SYSTEM_PROMPT},
            {"role": "user", "content": json.dumps(state, separators=(",", ":"))},
        ],
    }
    headers = {"Content-Type": "application/json"}
    if api_key:
        headers["Authorization"] = f"Bearer {api_key}"
    req = urllib.request.Request(
        endpoint.rstrip("/") + "/v1/chat/completions",
        data=json.dumps(payload).encode("utf-8"),
        headers=headers,
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            body = json.loads(resp.read().decode("utf-8"))
        choices = body.get("choices") or []
        content = choices[0].get("message", {}).get("content", "") if choices else ""
        return _extract_json_object(content)
    except (urllib.error.URLError, TimeoutError, json.JSONDecodeError, OSError, IndexError, KeyError):
        return None


def atomic_write_json(path: Path, data: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=".igl_", suffix=".tmp", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            json.dump(data, fh, indent=2)
        os.replace(tmp_name, path)
    finally:
        if os.path.exists(tmp_name):
            try:
                os.unlink(tmp_name)
            except OSError:
                pass


def maybe_speak_piper(
    text: str, piper_exe: str | None, piper_model: str | None, out_wav: Path, play_local: bool
) -> None:
    if not text or not piper_exe or not piper_model:
        return
    if not (Path(piper_exe).is_file() and Path(piper_model).is_file()):
        return
    try:
        subprocess.run(
            [piper_exe, "--model", piper_model, "--output_file", str(out_wav)],
            input=text.encode("utf-8"),
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            timeout=6,
            check=False,
        )
        if play_local and out_wav.is_file() and winsound is not None:
            winsound.PlaySound(str(out_wav), winsound.SND_FILENAME | winsound.SND_ASYNC)
    except (OSError, subprocess.SubprocessError):
        pass


def process_once(
    plugin_dir: Path,
    backend: str,
    endpoint: str,
    model: str,
    timeout: float,
    api_key: str,
    piper_exe: str | None = None,
    piper_model: str | None = None,
    play_local: bool = False,
) -> dict[str, Any] | None:
    state_path = plugin_dir / "igl_state.json"
    order_path = plugin_dir / "igl_order.json"
    if not state_path.is_file():
        return None
    try:
        if state_path.stat().st_size > MAX_STATE_BYTES:
            return None
        state = json.loads(state_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return None
    if not isinstance(state, dict):
        return None

    try:
        round_num = int(state.get("round", 0))
    except (ValueError, TypeError):
        return None
    round_id = str(state.get("round_id", "")).strip()
    sides_to_call = state.get("sides")
    if not isinstance(sides_to_call, list) or not sides_to_call:
        side = str(state.get("side", "T"))
        sides_to_call = [side]

    orders: dict[str, Any] = {
        "round": round_num,
        "round_id": round_id,
        "generated_at": round(time.time(), 2),
        "teams": {},
    }
    for side_key in sides_to_call:
        side_str = str(side_key).upper()
        if side_str not in ("T", "CT"):
            continue
        sub_state = dict(state)
        sub_state["side"] = side_str
        if backend == "ollama":
            raw = query_ollama(endpoint, model, sub_state, timeout)
        else:
            raw = query_openai_compat(endpoint, model, sub_state, timeout, api_key)
        order = validate_order(raw, side_str, round_num)
        if order:
            orders["teams"][side_str] = order
            if order.get("callout"):
                maybe_speak_piper(
                    order["callout"],
                    piper_exe,
                    piper_model,
                    plugin_dir / f"igl_voice_{side_str.lower()}.wav",
                    play_local,
                )

    if orders["teams"]:
        atomic_write_json(order_path, orders)
        return orders
    return None


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Optional Local-LLM IGL bridge for CS2 HumanBots (Ollama or OpenAI-compatible)."
    )
    parser.add_argument(
        "--plugin-dir",
        type=Path,
        required=True,
        help="Path to the HumanBots plugin directory containing igl_state.json",
    )
    parser.add_argument("--backend", choices=["ollama", "openai"], default="ollama")
    parser.add_argument(
        "--endpoint",
        default="http://127.0.0.1:11434",
        help="Local Ollama or OpenAI-compatible base URL (default: http://127.0.0.1:11434)",
    )
    parser.add_argument("--model", default="gemma4:e4b", help="Local LLM model name")
    parser.add_argument("--timeout", type=float, default=4.0, help="Per-call HTTP timeout in seconds")
    parser.add_argument("--poll", type=float, default=0.5, help="State file poll interval in seconds")
    parser.add_argument("--api-key", default=os.environ.get("IGL_API_KEY", ""), help="Optional API key")
    parser.add_argument("--piper-exe", default=None, help="Optional path to piper executable for TTS")
    parser.add_argument("--piper-model", default=None, help="Optional path to Piper .onnx voice model")
    parser.add_argument("--play-local", action="store_true", help="Play synthesized Piper WAV locally on Windows")
    parser.add_argument("--once", action="store_true", help="Process igl_state.json once and exit")
    args = parser.parse_args(argv)

    state_path = args.plugin_dir / "igl_state.json"
    if args.once:
        res = process_once(
            args.plugin_dir,
            args.backend,
            args.endpoint,
            args.model,
            args.timeout,
            args.api_key,
            args.piper_exe,
            args.piper_model,
            args.play_local,
        )
        print(json.dumps(res or {"status": "fallback_or_no_state"}, indent=2))
        return 0

    print(
        f"[HumanBots LLM-IGL] Watching {state_path} -> {args.backend} ({args.model} @ {args.endpoint}). Press Ctrl+C to stop.",
        flush=True,
    )
    last_mtime = -1.0
    try:
        while True:
            if state_path.is_file():
                mtime = state_path.stat().st_mtime
                if mtime > last_mtime:
                    last_mtime = mtime
                    res = process_once(
                        args.plugin_dir,
                        args.backend,
                        args.endpoint,
                        args.model,
                        args.timeout,
                        args.api_key,
                        args.piper_exe,
                        args.piper_model,
                        args.play_local,
                    )
                    if res:
                        for side, ord_obj in res.get("teams", {}).items():
                            print(
                                f"[R{res['round']} {side}] {ord_obj['tactic']} site={ord_obj['site'] or '-'} buy={ord_obj['buy']} | {ord_obj['callout']}",
                                flush=True,
                            )
            time.sleep(max(0.2, args.poll))
    except KeyboardInterrupt:
        print("\n[HumanBots LLM-IGL] Stopped.")
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
