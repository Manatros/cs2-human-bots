# Optional Local-LLM IGL & Piper TTS Bridge

CS2 HumanBots runs **100% standalone in C#** by default using its built-in UCB1 bandit and rule engine — you do **not** need Python, Ollama, or any GPU for normal play.

For enthusiasts and streamers who want a local Large Language Model to act as an In-Game Leader (IGL) during freeze-time and mid-round pivots, `tools/llm_igl/igl_bridge.py` provides a clean, strictly opt-in bridge.

## Design Principle: Cortex vs. Reflex

- **Cortex (`igl_bridge.py` + Ollama, ~0.2 Hz):** Decides high-level macro tactics (`Default`, `Split_Mid`, `Fake_Hit`, `Gamble_Stack`, etc.), target site (`A`/`B`/`Mid`), buy calls (`eco`/`force`/`full`/`save`), and a short natural team callout.
- **Reflex (`HumanBots.dll`, 64 Hz):** Handles all aiming, combat movement, weapon burst discipline, utility, fakes, clutches, and micro-decisions natively in C#.
- **Zero-stutter fallback:** If Ollama is stopped, slow (>4 s), or returns invalid JSON, HumanBots silently falls back to its built-in C# strat engine.

## Quick Start (Ollama)

1. Install [Ollama](https://ollama.com/) and pull a fast small model (e.g. `gemma4:e4b`, `qwen2.5:7b`, or `llama3.2:3b`).
2. Start CS2 HumanBots with external IGL mode enabled:
   - In the Windows Launcher GUI → **Advanced** tab → **IGL Mode: External Local LLM (Ollama)**, OR
   - In-game console: `humanbots_igl_mode external`
3. Start the bridge pointing to your sandbox or server plugin folder:

```powershell
python tools/llm_igl/igl_bridge.py `
  --plugin-dir "C:\CS2_HumanBots_Sandbox\game\csgo\addons\counterstrikesharp\plugins\HumanBots" `
  --backend ollama `
  --endpoint http://127.0.0.1:11434 `
  --model gemma4:e4b
```

### Optional Local Voice Callouts (Piper TTS)

HumanBots already plays Valve's built-in CS2 radio voicelines (`sas.*` / `phoenix.*`) with zero downloads. If you also want the LLM IGL's custom callout line spoken locally via [Piper TTS](https://github.com/rhasspy/piper):

```powershell
python tools/llm_igl/igl_bridge.py `
  --plugin-dir "<path-to-HumanBots-plugin-dir>" `
  --model gemma4:e4b `
  --piper-exe "C:\tools\piper\piper.exe" `
  --piper-model "C:\tools\piper\en_US-lessac-medium.onnx" `
  --play-local
```

### Protocol Files

- `igl_state.json` (written atomically by `HumanBots.dll` at freeze-time & mid-round triggers): map, round number, score, side economy, alive counts, bomb status, recent opponent pattern.
- `igl_order.json` (written atomically by `igl_bridge.py`): validated tactic, site, buy call, and sanitized short callout (`<= 64` ASCII chars). Stale orders (`> 15 s` or mismatched round) are ignored automatically.
