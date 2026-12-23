# CS2 HumanBots v1.3.0 — Architecture & Implementation Plan

**Date:** 2026-12-23
- **Status:** Approved for implementation and testruns.
**Target repo:** `Manatros/cs2-human-bots` (MIT; `src/BotControllerApi.Stub/` remains AGPL-3.0-only).

---

## 1. Problem & Evidence

Live `v1.1.0` / `v1.2.0` calibration (`cal7`–`cal10` on `de_dust2` & a custom map) plus a multilingual survey of the global CS2 bot ecosystem (English, Chinese, Russian, Brazilian Portuguese, Swedish, French) identified seven concrete gaps:

1. **Remaining aimbot/180°-snap feel at high ranks (`p20k`/`p25k`):** Even with `0% bot_aim head`, `cal10` measured `64.1%` bot-vs-bot HS at `p25k` because upstream `CS2-Bot-Improver` leaves Valve's internal spring/vision cvars cranked to extremes (`nav_smooth_spring_yaw_rotation_speed 999999`, `bot_max_vision_distance_override 30000`, `nav_potentially_visible_dot_tolerance -1`). Parameter research from MIT-licensed `yukilove193/CS2-Adjust-for-BOT-Improve` maps these exact levers to robotic snaps, 360° wall-prefires, and sticky tracking.
2. **No human teammate commandability:** Human players in offline 5v5 cannot ping A/B or type simple chat commands (`!a`, `!b`, `!eco`, `!save`, `!drop`, `!rank p15k`) to direct bot teammates mid-round.
3. **Unarbitrated action overrides & hidden-economy peeking:** Multiple micro-systems (movement, reload cancel, weapon swap, fake plays, combat crouches) can briefly compete for the same bot resources; CT helmet decisions should rely strictly on observable match intel (round history, MR12 loss bonus, observed/heard/killfeed T rifles) rather than inspecting hidden enemy cash.
4. **Under-used engine capabilities:** Upstream `XBribo/CS2-Bot-Controller` adds owned locks/buy plans and `StartLookAt`/`StartViewControl`/`SendVoiceFrame`, while currently deployed `BotController 0.9.2` does not yet expose `StartLookAt`. We need runtime-safe capability detection (graceful fallback on `0.9.2`, automatic upgrade on newer `BotController`) for anti-flash 180° turn-aways, sound-memory pre-aiming, and learned duel-hotspot pre-aim.
5. **High friction for average players:** Requiring PowerShell scripts and `~` developer console commands (`humanbots_team_t ...`) blocks casual players. A zero-dependency Windows GUI launcher + one-click presets + in-game `!bots` chat menu keeps the default experience effortless while exposing full power-user tuning under an Advanced tab.
6. **Optional LLM IGL extensibility:** Power users enjoy optional local LLM IGLs (e.g., Ollama) for freeze-time / mid-round strat calling (~0.2 Hz) without burdening default users with Python/GPU dependencies or letting an LLM touch 64 Hz aim/movement.
7. **International accessibility:** Chinese (`zh-CN`), Russian (`ru`), and Brazilian Portuguese (`pt-BR`) are the largest non-English offline-bot communities; localized READMEs and launcher labels open the project to them.

---

## 2. Fixed Decisions & Guardrails

- **Clean-room MIT policy:** `src/HumanBots/`, `launcher/`, `installer/`, and `tools/` stay strictly MIT-licensed. Zero code is copied from AGPL-3.0, GPL-3.0, or unlicensed repositories. Only MIT-licensed `yukilove193/CS2-Adjust-for-BOT-Improve` is credited in `THIRD_PARTY_NOTICES.md` for aim-spring/cvar reference research.
- **Backward compatibility with `BotController 0.9.2`:** Must compile cleanly against both `BotControllerApi.Stub` (CI) and local `BotControllerApi.dll` 0.9.2 (`-p:CS2_CSS_DIR=...`), with 0 errors and 0 warnings. Any post-0.9.2 `IBotControllerApi` methods (`StartLookAt`, `StartViewControl`, `AcquireLock`, `AcquireBuyPlan`, `SendVoiceFrame`) are invoked via cached runtime reflection with clean fallbacks.
- **VAC safety invariant:** Real Steam CS2 files are NEVER modified. All launchers/GUIs enforce `-insecure +sv_lan 1`, verify Steam `gameinfo.gi` untouched, refuse junctions/symlinks/Steam paths, and always unlink before writing sandbox files.
- **No commit/push without explicit release request.** No personal names or local PC paths in repo files (author: `Manatros`).
- **Map compile coordination:** Do NOT start local CS2 while custom map compiles are active; run live multi-server calibration tests on the dedicated test farm only when idle.

---

## 3. Modular Design & Write Scopes

### Package A — Core C# Plugin (`src/HumanBots/`)
Split new features into clean `partial class HumanBotsPlugin` files to keep maintainability high:
- `src/HumanBots/HumanBots.Arbiter.cs`:
  - Per-slot `ResourceArbiter` for independent `View`, `Movement`, `Fire`, and `Weapon` locks with priority tiers (`Objective/Nade > EmergencyReflex > Combat > Tactics`) and automatic TTL expiry.
  - Runtime-safe reflection adapter (`OptionalBotCtrl`) for post-0.9.2 `IBotControllerApi` (`StartLookAt`, `StopLookAt`, `StartViewControl`, `StopViewControl`, `AcquireLock`, `ReleaseLock`, `AcquireBuyPlan`, `ReleaseBuyPlan`) with clean fallback on `0.9.2`.
  - Diagnostic command `humanbots_arbiter` (optional debug view of active locks/capabilities).
- `src/HumanBots/HumanBots.CombatIntel.cs`:
  - **Rank-scaled engine cvars** (`nav_smooth_spring_yaw_rotation_speed`, `bot_max_vision_distance_override`, `nav_potentially_visible_dot_tolerance`) applied smoothly per active rank tier (and restored cleanly on `off` / unload), plus optional `humanbots_aim_feel <0.5..1.5>` multiplier for player customization.
  - **Weapon-specific `ShotCycle`** burst cap & recovery pause (AK-47 4–6 / 95ms, M4A4 5–7 / 80ms, M4A1-S 4–5 / 75ms, Galil/Famas/AUG/SG distinct timings, SMGs continuous mobile burst).
  - **Observable `EnemyEconomyIntel`:** Tracks enemy round outcomes, MR12 loss bonus, bomb plants, and observed surviving enemy rifles (from kills/damage/weapon fire within audible range) to drive CT helmet vs. kevlar-only buys without reading hidden enemy cash.
  - **Sound-memory & anti-flash look-away + learned duel hotspots:** Tracks decaying ~4s threat bearings (footsteps/gunfire/teammate deaths) and per-map duel hotspots; when `StartLookAt`/`StartViewControl` is available at runtime, executes 180° anti-flash flicks and corner/sound pre-aiming; on `0.9.2`, integrates cleanly with existing cover tuck + tactical aggression/focus tuning.
- `src/HumanBots/HumanBots.Orders.cs`:
  - **Human teammate orders:** Hooks `player_ping`, chatwheel/radio commands (`radio`, `radio1`, `radio2`, `radio3`, `playerchatwheel`), and team/all chat shortcuts (`!bots`, `!help`, `!rank <id>`, `!preset <name>`, `!a`, `!b`, `!mid`, `!fake a|b`, `!split a|b`, `!eco`, `!force`, `!save`, `!drop`, `!auto`, `!chat 0|1|2`, `!voice 0|1`, `!allchat 0|1`, `!roster`).
  - **One-word presets** (`friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq`) usable from both chat (`!preset ...`) and console (`humanbots_preset ...`).
  - **Fact-over-chatter arbitration:** `bomb_planted` and dropped C4 outrank older site orders; `!drop` immediately runs an affordable teammate weapon drop to the calling human.
  - **Opt-in External IGL File Bridge:** `humanbots_igl_mode rules|external` writes `igl_state.json` (freeze-time & mid-round triggers) and reads atomic `igl_order.json` when enabled, with instant silent fallback to built-in C# rules if absent or stale.

### Package B — Windows Launcher GUI, Installer Integration & Rank VPK Tuner (`launcher/`, `installer/`, `tools/rank_vpk_tuner.py`)
- `launcher/HumanBotsLauncher.ps1` + `Launch-HumanBots.bat`:
  - Zero-dependency Windows WPF GUI (native `PresentationFramework`, works out of the box on Windows 10/11).
  - **VAC-Safe Status Banner** verifying Steam CS2 `gameinfo.gi` hash/cleanliness, sandbox isolation, and no running `cs2.exe`.
  - **Simple Tab:** Map picker (Active Duty + auto-discovered custom maps), Preset Cards, Teamchat/Voice/All-Chat/Language (`EN / 简体中文 / Русский / Português`) selectors, **"Play Offline Safely"** and **"Install / Repair Sandbox"** buttons.
  - **Advanced Tab:** Custom T/CT 5-stack rank selectors, Aim-Feel slider (yaw rotation speed, vision distance, FOV cone), Fun Strats / IGL Mode (`Built-in Rules` vs `Optional Local Ollama IGL`), and Rank VPK Tuner trigger.
- `installer/launch_offline.ps1`:
  - Add safe optional parameters (`-Preset`, `-Chat`, `-Voice`, `-AllChat`, `-AimFeel`, `-IglMode`) validated with strict regexes and written cleanly to `humanbots_autorun.cfg` (always unlink-before-write).
- `tools/rank_vpk_tuner.py`:
  - Clean-room MIT CLI tool to generate/inspect rank-calibrated `botprofile.vpk` aim-spring & `bt_config.kv3` parameters (`aim_ready_angle_tolerance`, `aim_target_acquisition_angle_penalty`, `aim_target_tracking_lerp_time`, `aim_punch_angle_reaction_chance`, `nav_smooth_spring_yaw_rotation_speed`) for all 13 rank tiers (`p5k`–`p25k`, `c_s2`–`c_ge`, `pro`).

### Package C — Optional Local Ollama IGL Bridge + Multilingual Docs + CI Packaging (`tools/llm_igl/`, `README.*.md`, `docs/`, `.github/workflows/build.yml`)
- `tools/llm_igl/igl_bridge.py` + `docs/LLM_IGL.md`:
  - Opt-in local Python daemon watching `igl_state.json`, calling local Ollama (`http://localhost:11434/api/chat`) or OpenAI-compatible local APIs at ~0.2 Hz (freeze-time & mid-round pivots only), validating strict JSON output, writing atomic `igl_order.json`, with optional Piper TTS local audio hook. Zero dependency for normal players.
- Multilingual docs: `README.zh-CN.md`, `README.ru.md`, `README.pt-BR.md`, language bar in `README.md`, `docs/LAUNCHER.md`, updated `CHANGELOG.md` (v1.3.0), `THIRD_PARTY_NOTICES.md`, and `build.yml` packaging `launcher/` into the Release ZIP.
- Added 2026-12-23 (separate thread, multilingual expansion): 13 further languages in `docs/i18n/` and `launcher/translations.json`, checked by `tools/check_i18n.py` and the launcher `-SelfTest`. When launcher strings or chat commands change, update these files too.

---

## 4. Definition of Done ("Fertig, wenn")

1. **Builds green:** `dotnet build` succeeds with **0 errors / 0 warnings** against BOTH `BotControllerApi.Stub` AND real `BotControllerApi.dll` (0.9.2). No stub DLL, PDB, or local paths in `dist/HumanBots/`.
2. **All scripts & tools verified:** PowerShell syntax + WPF XAML parse + dry-run VAC guard checks pass; Python syntax + unit tests for `rank_vpk_tuner.py` and `igl_bridge.py` pass; Privacy & `gitleaks` scans = 0 hits.
3. **Cross-provider review passed:** Independent review by Codex GPT-6.2 Sol completed and all critical/high/medium findings resolved.
4. **Live multi-server calibration testruns passed:**
   - Full rank sweep (`p5k`, `p15k`, `p20k`, `p25k`, `pro`) + mixed 5-stack on `de_dust2` (24 rounds each, 5v5, `speed x3.0`, 0 crashes, 0 exceptions, 0 `SetBotProfile failed`).
   - Verified `p25k` HS% brought down closer to real human ceiling (`~52–58%`) via aim-spring/vision cvar scaling while preserving monotone ADR/nade/movement separation.
   - Verified new v1.3 features logged cleanly (`EnemyEconomyIntel`, `ShotCycle`, `Arbiter`, presets/orders, cvars restored on unload).
5. **Sandbox synced & ready:** Verified `v1.3.0` DLL + `personalities.json` synced into the isolated offline sandbox (Steam CS2 verified untouched).

---

## 5. Risks & Mitigations

- **BotController 0.9.2 missing newer methods (`StartLookAt` / `AcquireLock`):** Mitigated by runtime reflection discovery with clean fallback — zero `MissingMethodException` or crash risk.
- **Map compile collision:** Never launch CS2 locally while a map compile is running, and check that test machines are idle before every batch.
- **Engine cvar leakage after match/unload:** `RestoreEngineDefaults()` explicitly restores `nav_smooth_spring_yaw_rotation_speed`, `bot_max_vision_distance_override`, and `nav_potentially_visible_dot_tolerance` on `off` / `Unload`.
- **Chat command abuse on dedicated servers:** All config-changing chat commands (`!rank`, `!preset`, `!chat`, `!voice`, `!allchat`) enforce the same `IsAuthorized` / loopback-LAN admin guard as console commands, while tactical teammate orders (`!a`, `!b`, `!eco`, `!save`, `!drop`) work for any living human teammate.

---

## 6. Test Results (2026-12-23)

12 matches of 24 rounds each, 5v5, `x3.0`: `cal11` (`p5k`, `p15k`, `p20k`, `p25k`, `pro` on `de_dust2`, `p15k` on a custom map) and `cal12` (`p20k` x2, `pro` x2, `p25k`, preset `friendgroup`). 0 crashes, 0 exceptions. `SetBotProfile failed` appeared twice in `cal11`; after the alive check it did not appear in `cal12`.

Headshot share on `de_dust2`, all matches pooled, 95% margin from the kill count:

| Rank | v1.1/1.2 | v1.3.0 | Target |
|---|---|---|---|
| p5k | 32.0 ±5.2 | 35.6 ±7.7 | 29-36 |
| p15k | 46.4 ±3.9 | 43.7 ±7.7 | 42-48 |
| p20k | 54.1 ±3.9 | 59.3 ±4.6 | 47-53 |
| p25k | 64.1 ±3.4 | 57.9 ±5.6 (49.4 and 67.1) | 50-56 |
| pro | 65.4 ±4.5 | 67.1 ±4.4 | 52-59 |

**Goal missed:** the aim cvars do not measurably lower the headshot share at high ranks. The next attempt needs another lever.
**Mixed stacks:** in `friendgroup` the ranks separate broadly, from 8 to 31 ADR for `p5k` up to 105 to 154 ADR for `p25k`.
**Not tested:** human orders in a live match, look-at features (need a newer BotController), and the final clamp of the starting loss count (build only).
