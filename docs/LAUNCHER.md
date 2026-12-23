# Windows Launcher GUI & In-Game Quick Commands

CS2 HumanBots v1.3.0 is designed so average players never have to touch PowerShell or the developer console (`~`).

## 1. Double-Click Windows Launcher

Run **`launcher\Launch-HumanBots.bat`** (uses native Windows WPF — no Python, Node, Electron, or .NET SDK required).

### Simple Mode (Default Tab)
- **VAC-Safe Status Bar:** Automatically verifies that your real Steam CS2 directory has no `addons/` folder and an unmodified `gameinfo.gi`, that your isolated hardlink sandbox is intact, and that no other `cs2.exe` is running.
- **Language Switcher:** Switch UI labels live between 17 languages. The launcher starts in your Windows language when it is available. Languages beyond English, 简体中文, Русский, and Português are stored in `launcher/translations.json`. The selected language is also used for bot chat and command replies in the match.
- **Map Selector:** Includes all Active Duty maps and automatically detects custom `.vpk` maps installed in your sandbox.
- **One-Click Presets:**
  - **Match My Rank:** Pick any single Premier (`p5k`–`p25k`), Competitive (`c_s2`–`c_ge`), or `pro` tier.
  - **Friend Group 5-Stack:** Mixed `5k, 10k, 15k, 20k, 25k` on both teams.
  - **Silver Chaos:** Full `c_s2` low-rank lobby.
  - **Balanced 15k:** Solid mid-high Premier (`p15k`).
  - **FACEIT 10 Sweat:** High-skill `p25k` lobby.
  - **Tier-1 Pro Scrim:** `pro` tier.
  - **SoloQ Mix:** Realistic mixed `10k–20k` lobby.
- **Quick Toggles:** Bot Teamchat (`Off / Paced / Verbose`), Native Radio Voicelines (`On / Off`), and All-Chat (`On / Off`).

### Advanced Tab
- Customize every single slot of T and CT 5-stacks independently.
- Adjust the **Aim-Feel Slider** (`0.50` softer .. `1.00` demo-calibrated .. `1.50` sharper) to fine-tune bot yaw turn speed and vision range without editing VPKs.
- Toggle **IGL Mode** between **Built-in Rules (Default)** and **External Local LLM (Ollama)**.
- Quick buttons to open your sandbox folder or edit `personalities.json`.

---

## 2. Zero-Console In-Game Chat Commands

Inside a match, press **Y** (all chat) or **U** (team chat):

### Tactical Teammate Orders (any living human teammate)
- **Native CS2 Pings & Radio:** Use CS2's chatwheel ("Ping Site A/B"), middle-click ping, or radio commands — bots recognize site calls automatically. Real engine facts (`bomb_planted` or a dropped C4) always override older pings.
- `!a` / `!b` / `!mid` — Direct living bot teammates to attack/focus A, B, or Mid.
- `!fake a` / `!fake b` — Fake one site and pivot to the other.
- `!split a` / `!split b` — Run a mid-split toward A or B.
- `!eco` / `!force` / `!save` — Call team economy for the round or tell bots to save weapons.
- `!drop` — Ask an affordable bot teammate to drop you a rifle/SMG immediately.
- `!auto` — Hand tactical calling back to the bots' built-in IGL.

### Match & Difficulty Controls (host / LAN loopback / admin)
- `!bots` or `!help` — Show available chat commands.
- `!rank p15k` — Switch global rank live (`p5k`..`p25k`, `c_s2`..`c_ge`, `pro`, `off`).
- `!preset friendgroup` — Apply a one-word preset (`friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq`).
- `!aimfeel 0.85` — Make bot aim/turn speed softer (`0.5`–`1.5`, default `1.0`).
- `!chat 0|1|2`, `!voice 0|1`, `!allchat 0|1` — Toggle comms live.
- `!botlang de` — Language of bot chat and replies for everybody. `!botlang auto` follows each player's own language (`!lang de`).
- `!roster` — Print active bot ranks, personalities, and match form.
