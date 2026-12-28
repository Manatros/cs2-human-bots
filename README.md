# CS2 HumanBots — Human-Like, Rank-Calibrated Counter-Strike 2 Bots

**Language:** **English** · [简体中文](README.zh-CN.md) · [Русский](README.ru.md) · [Português (BR)](README.pt-BR.md) · [Deutsch](docs/i18n/README.de.md) · [Español](docs/i18n/README.es.md) · [Français](docs/i18n/README.fr.md) · [Italiano](docs/i18n/README.it.md) · [Polski](docs/i18n/README.pl.md) · [Čeština](docs/i18n/README.cs.md) · [Українська](docs/i18n/README.uk.md) · [Türkçe](docs/i18n/README.tr.md) · [العربية](docs/i18n/README.ar.md) · [日本語](docs/i18n/README.ja.md) · [한국어](docs/i18n/README.ko.md) · [Bahasa Indonesia](docs/i18n/README.id.md) · [Tiếng Việt](docs/i18n/README.vi.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![CS2](https://img.shields.io/badge/Game-Counter--Strike%202-orange.svg)](https://www.counter-strike.net/)
[![CounterStrikeSharp](https://img.shields.io/badge/Runtime-CounterStrikeSharp%20%2F%20.NET%2010-purple.svg)](https://docs.cssharp.dev/)
[![Offline Only](https://img.shields.io/badge/Mode-Offline%20Only%20(-insecure)-brightgreen.svg)](SECURITY_VAC.md)

Human-like Counter-Strike 2 bots calibrated against real CS2 Premier and Competitive demos — with 19 JSON personalities, mixed-rank 5-stacks, human micro-decisions, data-driven custom-map grenade training, and a VAC-isolated offline setup.

**Quick decision:** [Windows Offline Player](#windows-offline-player) · [Dedicated Server Admin](#dedicated-server-admin) · [Custom Map Maker](#custom-map-maker)

> **Offline safety & disclaimer:** Unofficial community project — not affiliated with or approved by Valve. The installer creates an isolated hardlink sandbox outside your Steam library and the launcher enforces `-insecure +sv_lan 1`. Use at your own risk: **never** use on VAC-secured matchmaking or third-party anti-cheat platforms (e.g., FACEIT), and launch real Steam CS2 normally for online play. Read [SECURITY_VAC.md](SECURITY_VAC.md) before installing.

---

## How this differs from CS2-Bot-Improver

| Area | CS2-Bot-Improver | CS2 HumanBots |
|---|---|---|
| Foundation | Public bot control, aim, and nade APIs | Builds cleanly on top of `CS2-Bot-Improver` and `BotControllerApi` |
| Skill calibration | Strong aiming and utility behavior | Human rank calibration for 5k–25k+, Competitive ranks, and Pro |
| Personalities | Bot behavior and weapon control | 19 JSON personalities, roles, styles, and solo/team archetypes |
| Team composition | Primarily single-rank operation | Mixed-rank 5-stacks, persistent through halftime |
| Decision variety | Bot-controller mechanics | Micro-decisions, fun strats, economy/drops, and optional teamchat |
| Offline use | Server-side plugin | Dedicated-server plugin plus a VAC-isolated Windows hardlink setup |

HumanBots does not replace the bot controller ecosystem. It supplies rank calibration and personality policy through the public runtime APIs.

## Why This Exists

Valve's stock CS2 bots play passively and use no coordinated utility. Uncalibrated pro-level bot mods can aim near aimbot headshots and throw identical utility patterns across every skill level.

**CS2 HumanBots** sits on top of [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) and [ed0ard/CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) (`BotControllerApi`, `BotAimImprover`, `NadeSystem`) to bridge that gap:

- **Calibrated to Real Human Demos:** Benchmarked against real CS2 `.dem` replays (filtered against obvious spinbot/rage cheaters) so bots match real human **Headshot %**, **Grenades/Round**, **Utility Damage**, **Duel Distance**, **Trade Rate**, and **Economy Discipline** — capped at realistic Global Elite (~52–56% HS) for human tiers, with a separate `pro` tier for Tier-1 play.
- **19 Extensible Player Personalities (`personalities.json`):** Every role (`entry`, `awper`, `rifler`, `lurker`, `support`) comes in `aggressive`, `neutral`, and `defensive` variants — plus realistic solo-queue archetypes (**SoloQ Hero**, **K/D Baiter**, **Perma-Forcer**, **Team Captain/IGL**) distributed realistically by rank. Each bot keeps its playstyle throughout the match (with natural match-to-match form variance) so human players can read and counter them.
- **Mixed-Rank 5-Stack Friend Simulation:** Mix completely different ranks inside the same team (e.g., `humanbots_team_t p5k,p10k,p15k,p20k,p25k`) to simulate a real friend group spanning multiple skill brackets.
- **Dedicated Server & Custom Map Playtesting Ready:** Works seamlessly on private practice servers, Linux/Windows dedicated servers, and custom Workshop maps (including an automated grenade lineup evaluator/trainer).

## New in v1.6: Voices, Clear Calls & Fair Senses

- **AI voices over voice chat:** every personality has its own voice, the caller makes most of the calls. Runs on your computer, see [docs/VOICES.md](docs/VOICES.md).
- **Calls that say what happens:** "fake B, then we all go A". The bots then really make noise at B and walk to A.
- **Reactions:** they switch site when the first one is stacked, CTs rotate on what they have seen or heard, and somebody fetches a dropped bomb.
- **Expectation and surprise:** bots watch the angles where they expect you. Come from there and they are faster, come from somewhere else and they are late. Every bot has strong and weak sides, learns common angles per map and remembers what you did this match ([docs/SKILLS.md](docs/SKILLS.md)).
- **Fair senses:** normal field of view and hearing range. You can sneak past a bot that looks away. `humanbots_senses upstream` brings back the old behavior.
- **Grenades without wallhack:** HumanNades throws at the last known position, for the plan, or at a common spot in preparation.

## New in v1.3: Launcher, Team Orders & Presets

- **Windows launcher:** `launcher/Launch-HumanBots.bat` picks map, ranks, and presets, and checks that your Steam installation is untouched. No console needed. See [docs/LAUNCHER.md](docs/LAUNCHER.md).
- **Orders for your bot teammates:** ping a site, use the radio, or type `!a`, `!b`, `!mid`, `!fake a`, `!split b`, `!eco`, `!force`, `!save`, `!drop`. `!auto` hands the calls back to the bots, `!bots` lists all commands.
- **Match presets:** `!preset friendgroup` or `humanbots_preset friendgroup` (also `silver`, `balanced`, `faceit10`, `pro`, `soloq`).
- **Optional local LLM caller:** off by default, see [docs/LLM_IGL.md](docs/LLM_IGL.md).

Known limits of this version are listed in the [changelog](CHANGELOG.md).

## v1.2 Macro Strats, Micro Plays, Clutches & Realistic Comms

- **Expanded Macro Strats (UCB1 Bandit Learned):**
  - **T-Side (8 strats):** `Default`, `Fast_Exec`, `Slow_Contact`, `Split_Mid`, `Aggro_Rush`, plus **`Fake_Hit`** (1–2 decoys sell early noise before main pack pivots to the open site), **`Lurk_Split`** (4-1 split with dedicated off-site flank lurker), **`Late_Exec`** (patient utility drain followed by a synchronized late-round execute), and **Hero AK** eco buys.
  - **CT-Side (7 strats):** `Standard_Hold`, `Passive_Retake`, `Aggro_Info`, `Heavy_Anchor`, plus **`Gamble_Stack`** (high-teamwork low-rotate stack, boosted on CT ecos), **`Anti_Eco_Long`** (disciplined long-range anti-eco hold), and **`Double_Aggro`** (coordinated 2-man early info push).
- **Executable Micro & Psychological Plays (Rank- & Personality-Scaled):**
  - **Fake Plant (Bait Peek):** Initiates C4 plant beep, cancels onto primary weapon, and holds the angle for baited CT swings (never fakes with `< 14s` left).
  - **Fake Defuse & Stick Logic:** Taps defuse sound then holds angle for T swings, automatically switching to **sticking the defuse** once the C4 timer approaches the 5s/10s kit threshold.
  - **Fake Reload (Sound Bait):** Plays reload click with `>= 6` bullets left, quick-switches to cancel, and holds for greedy peeks.
  - **Trigger Discipline:** Lurkers and post-plant Ts briefly hold fire to let enemies pass or burn clock (cancels instantly if shot).
  - **Combat Movement & Utility Craft:** Duck-peeking (`IN_DUCK`), A-D counter-strafing between bursts, shoulder-jiggles, **wide swings** for aggressive riflers/entries, **smoke-fade edge plays**, **anti-flash cover tucks**, and **one-and-done post-kill repositions**.
- **1vX Clutch System & Radio Silence:** Detects 1v1–1v5 clutches, tightens clutch focus/pacing (T post-plant plays clock), delivers ONE final pro-formula info callout (`[place] + [HP/lit] + [weapon]`), then enforces **clutch radio silence** for dead teammates (with rare low-rank ego backseat slips).
- **Realistic Comms + Native CS2 Agent Voicelines:**
  - Bots call out macro plans, role plays, fakes, flashes, saves, weapon drops (`ty` replies), and pro-formula death info using live map place names (`LastPlaceName`) plus authentic CS match phrasing (`ns`, `nt`, `wp`, `gh`, `glhf`, `gg`).
  - Paired with verified native CS2 agent radio voicelines (`sas.*` for CT, `phoenix.*` for T from `pak01_dir.vpk` via `EmitSound` to teammates only — zero custom sound downloads required).
  - Controlled via `humanbots_chat 0|1|2`, `humanbots_voice 0|1`, and `humanbots_allchat 0|1`.
  - How much is said depends on the rank: silvers call almost nothing, pros call short and exact. Values, sources and limits: [docs/INFORMATION.md](docs/INFORMATION.md). Switch with `humanbots_comms rank|full`.
  - Bot chat and command replies in 17 languages. `humanbots_lang auto` follows each player's CounterStrikeSharp language (`!lang de`), a fixed code applies to everybody.

---

## Measured Calibration vs. Real Human CS2 Demos (`de_dust2`, v1.1.0)

Measured on **`HumanBots v1.1.0`** with overkill-free HP-tracked damage (`tools/demo_bench.py` on real `.dem` replays vs. `tools/metrics_ext.py` on 24-round live CS2 server runs). Note that demos count grenade detonations while `metrics_ext.py` counts server-log `threw` events. Use `--per-bot --skip 0` to reproduce mixed 5-stack per-rank stats.

| Tier / Source | HS % | True ADR | Nades / Rd | Util Dmg | Trade % (≤5s) | Median Duel (m) | Crouches / A-D / Jiggles |
|---|---:|---:|---:|---:|---:|---:|---|
| **Real Human Demo (`de_dust2`, ~16k Premier)** | **48.6%** | **76.8** | **12.6** | **3.48** | **18.0%** | **13.9 m** | 17–43% crouch |
| **HumanBots `p5k` (Premier 5,000)** | 30.8% | 79.5 | 4.2 | 0.99 | 16.7% | 10.6 m | 64 / 1 / 0 |
| **HumanBots `p10k` (Premier 10,000)** | 37.0% | 78.2 | 6.8 | 1.84 | 14.4% | 10.5 m | baseline (`cal7`) |
| **HumanBots `p15k` (Premier 15,000)** | **46.1%** | **82.6** | **11.6** | **4.80** | **24.8%** | **12.9 m** | **132 / 35 / 47** |
| **HumanBots `p20k` (Premier 20,000)** | 54.9%* | 73.3 | 13.1 | 4.24 | 13.8% | 14.4 m | 121 / 73 / 219 |
| **HumanBots `p25k` (Premier 25,000+ / Global)** | 64.1%† | 79.8 | 13.2 | 3.64 | 21.2% | 14.5 m | 136 / 100 / 244 |
| **HumanBots `pro` (Tier-1 Pro)** | 72.6% | 74.7 | 16.1 | 3.41 | 17.1% | 14.2 m | 131 / 99 / 293 |

*\*`p20k` HS% is the 2-match average across `cal9` (`43.6%`) and `cal10` (`66.2%`, single 21-round match variance). †All human tiers (`c_s2`–`c_ge`, `p5k`–`p25k`) use **0% `bot_aim head`** (`body`/`mixed` only); bot-vs-bot HS% naturally runs slightly higher than human-vs-human because bots follow smoother NAV paths than A-D strafing human opponents — against a human with real movement, effective HS% balances out naturally.*

### Verified v1.1 Mixed 5-Stack & 1v1 Separation (`de_dust2`, live server runs)

- **Mixed 5-Stack (`p5k,p10k,p15k,p20k,p25k` on both teams, 24 rounds through halftime, `metrics_ext.py --per-bot --skip 0`):**
  - `p5k`: **5.5 avg kills / 26.9 ADR** → `p10k`: **12.0 kills / 53.8 ADR** → `p15k`: **21.0 kills / 99.8 ADR** → `p20k`: **20.0 kills / 93.5 ADR** → `p25k`: **31.0 kills / 126.1 ADR** (`54.8% HS`).
  - Zero halftime rank swaps (`0` re-assignments after round 12), `0` rejected `SetBotProfile` patches.
- **1v1 Isolation (`p25k` vs. `p5k`, 24 rounds through halftime):**
  - `p25k` won **19–5 (79.2%)** across 24 rounds through halftime (both sides, zero rank swap).
- **CPU / Timescale Equivalence (`p15k`, `de_dust2`):**
  - 1 solo server at `host_timescale 1.0` (~1.18 GB RAM) vs. 5 parallel servers (50 bots) at `host_timescale 3.0`: **40.0% vs. 38.4% HS**, **18.0% vs. 19.2% Trade**, **2.96 vs. 3.31 UtilDmg**, **0 slow frames / 0 warnings**.

Full methodology, anti-cheater demo filtering rules, and role statistics: [docs/RANK_BENCHMARKS.md](docs/RANK_BENCHMARKS.md).

---

## Supported Ranks

| Group | Command IDs |
|---|---|
| **Premier (5k steps)** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive (every 3rd rank)** | `c_s2` (Silver II), `c_se` (Silver Elite), `c_gn2` (Gold Nova II), `c_mg1` (MG1), `c_dmg` (DMG), `c_lem` (LEM), `c_ge` (Global Elite) |
| **Tier-1 Pro** | `pro` |

---

## Console Commands (Offline & Dedicated Server)

```text
humanbots_rank p15k                              # Set both teams to Premier 15k (with rank-accurate personalities)
humanbots_rank pro                               # Tier-1 Pro tier
humanbots_rank off                               # Disable HumanBots overrides

# Simulate mixed-rank 5-stack friend lobbies:
humanbots_team_t p5k,p10k,p15k,p20k,p25k         # Mixed T-side friend stack
humanbots_team_ct c_s2,c_gn2,c_mg1,c_dmg,pro     # Mixed CT-side stack
humanbots_chat 1                                   # Team callouts: 0 = off, 1 = paced (default), 2 = verbose
humanbots_voice 1                                  # Native CS2 radio voicelines for teammates: 0 = off, 1 = on
humanbots_allchat 1                                # Rare realistic all-chat (glhf, ns, gh, gg): 0 = off, 1 = on
humanbots_comms rank                               # How much bots tell each other: rank (default) or full (as in v1.6.0)
humanbots_comms_scale 1.0                          # More or fewer calls in rank mode: 0.0 to 2.0
humanbots_temper 1.0                               # Rank-based tilt and selfish acts: 0.0 (off) to 2.0 (default 1.0)
humanbots_tts 1                                    # AI voices over voice chat: 0 = off, 1 = on, status = check
humanbots_senses fair                              # Bot sight and hearing: fair (default) or upstream
humanbots_hear_high_step 600                       # Hearing by rank: humanbots_hear_<low|mid|high|pro>_<step|gun|error>
humanbots_airmove forward                          # Speed in the air: forward, human (strict), off (as BotState does it)
humanbots_brain on                                 # Expected angles, surprise, skill profiles: on, off, start_t, start_ct
humanbots_setups on                                # Default setups, attacks and planned grenades per map: on, off, start_t, start_ct
humanbots_skills                                   # Strong and weak sides of every bot
humanbots_decision_log 0                           # Shadow log arbiter preemptions, denials and atomic leases (0|1)
humanbots_drill status                             # Repeatable offline drills: peek|trade|retake|clutch|util|eco|hold|save|load|seed|auto|off (chat: !drill ...)
humanbots_lang auto                                # Language of bot chat and replies: auto, en, de, es, fr, ru, zh-CN, ...

# Inspect or override individual bots:
humanbots_slot 2 p20k awper_aggro                # Slot 2 -> 20k Aggressive AWPer (flick playmaking sniper)
humanbots_personalities                          # List all loaded JSON personalities
humanbots_roster                                 # Print active bot ranks, personalities & match form
```

---

## Compatibility & Dependency Matrix

| Component | Supported mode / requirement |
|---|---|
| Counter-Strike 2 | Windows client for the offline sandbox; LAN/private offline use |
| CS2 Dedicated Server | Linux or Windows server |
| Metamod:Source | 2.x |
| CounterStrikeSharp | Installed server-side with HumanBots |
| CS2-Bot-Improver | Installed server-side; provides `BotControllerApi` plus runtime bot controls |
| [CS2-Bot-Nav](https://github.com/ed0ard/CS2-Bot-Nav) 1.2.0 | Optional, installed by `install_extras.ps1`; without it bots do not walk to the called site |
| [Pocket TTS](https://github.com/kyutai-labs/pocket-tts) | Optional, installed by `install_extras.ps1`; needed for AI voices |
| .NET 10 SDK | Required only to build from source |
| Release ZIP | End users can install the plugin without the .NET 10 SDK |

## Quickstart

### Windows Offline Player

The default end-user path is the Release ZIP. Building from source requires the .NET 10 SDK only.

```powershell
# 1. If building from source, create the plugin package
dotnet build src/HumanBots/HumanBots.csproj -c Release -o dist/HumanBots
dotnet build src/HumanNades/NadeSystem.csproj -c Release -o dist/HumanNades

# 2. Create or refresh the isolated sandbox and copy BotImprover overlay files
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"

# 3. Launch with hardcoded -insecure +sv_lan 1
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

The copy footprint is approximately **~500 MB** for non-`.vpk/.dll/.exe` files such as `.webm`, `.vtex_c`, `.ttf`, `cfg`, and mods; large `.vpk`, `.dll`, and `.exe` files are hardlinked when possible. An **NTFS volume is required** for the Steam and sandbox locations. Hardlinks fail safely without modifying Steam; unsupported or cross-volume setups are rejected or redirected.

Layouts are intentionally different:
- **Release ZIP:** `HumanBots/` and `HumanNades/` are at the ZIP root.
- **Source build:** `dist/HumanBots/` and `dist/HumanNades/` are generated by the build commands.

Linux dedicated servers use `installer/install_server.sh` to install the plugin package into the CS2 server.

CounterStrikeSharp minimum: **.NET 10**, built against `1.0.380`.

### Dedicated Server Admin

Requires a CS2 Dedicated Server with [Metamod:Source](https://www.sourcemm.net/), [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp), and [ed0ard/CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) (which bundles [XBribo/CS2-Bot-Controller](https://github.com/XBribo/CS2-Bot-Controller), `BotAimImprover`, and `NadeSystem`). For public community servers, follow [Valve's CS2 Server Guidelines](https://help.steampowered.com/en/faqs/view/07AF-502E-A104-BD4B) (HumanBots does not falsify displayed scoreboard or profile ranks).

1. Copy everything in `dist/HumanBots/` into `game/csgo/addons/counterstrikesharp/plugins/HumanBots/`; a Release ZIP layout provides the same plugin directory at `HumanBots/` in the ZIP root.
2. Add `humanbots_rank p15k` (or a mixed stack `humanbots_team_t ...`) to your server config (`server.cfg` or match config).
3. Optional: Add custom personalities directly to `personalities.json` without recompiling — see [docs/PERSONALITIES.md](docs/PERSONALITIES.md).

### Custom Map Maker

Clone the repository to obtain `tools/` and run `tools/nade_trainer.py` locally. The Release ZIP ships the plugin, installers, and `docs/`, but not `tools/`. Use a custom map test server and collect `server.log` runs; no bundled map farm or redistributed map geometry is required.

`humanbots_slot` and single-team `humanbots_team_t` / `humanbots_team_ct` stacks activate HumanBots. Bots not assigned a rank or stack default to `p15k`. `humanbots_slot` overrides apply only to the current map and do not persist across map changes.

## Troubleshooting

- **Metamod is not loading:** verify the server has a 2.x Metamod installation and the `Game csgo/addons/metamod` entry in `game/csgo/gameinfo.gi` (not a `metamod.vdf` entry); never add this entry to the real Steam CS2 installation.
- **`BotControllerApi` is missing:** install CS2-Bot-Improver into the dedicated server or sandbox and confirm `BotControllerApi.dll` is present under the CounterStrikeSharp shared runtime location. HumanBots depends on that public runtime capability.
- **Cross-drive hardlink behavior:** NTFS hardlinks require the same volume. Unsupported setups fail safely instead of modifying Steam; for the supported Windows sandbox, place both locations on an NTFS volume that can share hardlinks.
- **Verify a clean Steam folder:** close every `cs2.exe`, confirm `game/csgo/addons/` and the Metamod entry in `game/csgo/gameinfo.gi` are absent from the real Steam installation, then launch CS2 normally through Steam for VAC-secured play.

---

## Custom Maps Case Study

CS2 HumanBots is built to help map makers playtest custom maps with realistic human skill brackets instead of mindless rush-bots. Using the server-log workflow on a custom competitive 5v5 defusal map (case study metrics only; no map files are redistributed here), we:
- Evaluated and pruned existing `NadeSystem` JSON lineups across 1,000+ rounds; an external Gen-3 hotspot research workflow separately generated +126 combat-hotspot lineups targeting real chokepoints.
- Raised bot utility damage on the custom map from `0.48` to `5.81` per player/round and matched real human flash ratios (`10.0s enemy / 2.8s team`).

Read the step-by-step custom map workflow in [docs/CUSTOM_MAPS.md](docs/CUSTOM_MAPS.md).

---

## Repository Layout

```text
src/HumanBots/           # CounterStrikeSharp (.NET 10) plugin + extensible personalities.json
src/HumanNades/          # Modified NadeSystem (AGPL-3.0), separate plugin
installer/               # VAC-isolated NTFS hardlink sandbox installer & -insecure launcher + server helper
tests/                   # Offline tests for hearing and dialogue, match simulator
tools/                   # Python demo benchmarker (anti-cheater filtered), log metrics & nade trainer
docs/                    # Rank benchmarks, personality guide, custom map workflow
SECURITY_VAC.md          # Detailed anti-cheat safety architecture & verification checklist
```

---

## Credits, License & Disclaimer

- **Author:** **Manatros**
- **License:** [MIT License](LICENSE) for all original code, scripts, and documentation by Manatros, **except** `src/HumanNades/` (modified CS2-Bot-NadeSystem, **AGPL-3.0**, [src/HumanNades/LICENSE](src/HumanNades/LICENSE)) and `src/BotControllerApi.Stub/` which is licensed under **AGPL-3.0-only** ([src/BotControllerApi.Stub/LICENSE](src/BotControllerApi.Stub/LICENSE), derived from [XBribo/CS2-Bot-Controller](https://github.com/XBribo/CS2-Bot-Controller) and excluded from runtime releases). Commercial or redistribution rights under MIT apply only to original MIT-licensed files and remain subject to all upstream third-party licenses and Valve terms — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- Built on top of the open-source ecosystem: [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp), [Metamod:Source](https://www.sourcemm.net/), [XBribo/CS2-Bot-Controller](https://github.com/XBribo/CS2-Bot-Controller), [ed0ard/CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver), and [demoparser2](https://github.com/LaihoE/demoparser).
- **Disclaimer:** Unofficial community project. Not affiliated with, endorsed by, or approved by Valve, HLTV, BLAST, Leetify, Refrag, or any other named party. All trademarks belong to their respective owners. Use at your own risk.
