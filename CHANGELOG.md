# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project follows semantic-style versioning for releases.

## [1.2.0] - 2026-12-23

### Added
- Expanded UCB1-learned macro strats: T-side `Fake_Hit`, `Lurk_Split`, `Late_Exec`, and Hero AK eco buys; CT-side `Gamble_Stack`, `Anti_Eco_Long`, and `Double_Aggro`.
- Executable psychological & micro plays: **fake planting** (baiting CT peeks), **fake defusing** with C4-clock-aware **stick-defuse** cutoff, **fake reloading**, **trigger discipline** holds, **wide swings**, **smoke-fade edge plays**, **anti-flash cover tucks**, and **one-and-done post-kill repositions**.
- Automatic **1vX clutch system** with focus tightening, clock-aware T post-plant pacing, pro-formula death handoff callouts using live map place names (`LastPlaceName`), and **clutch radio silence** for dead teammates.
- Native CS2 agent radio voicelines (`sas.*` / `phoenix.*` via `EmitSound` to teammates only) toggled by `humanbots_voice 0|1`.
- Expanded realistic CS matchmaking callouts & reactions (`humanbots_chat 0|1|2`, `humanbots_allchat 0|1`) plus optional JSON personality fields `fakePlayScale`, `clutchScale`, and `commChattiness`.

## [1.1.0] - 2026-12-23

### Added
- Human rank calibration and full-rank re-measurement preparation.
- 19 JSON personality profiles with role, style, temperament, and behavior fields.
- Mixed-rank 5-stack teams across both teams with persistent halftime identity.
- Human micro-decisions for knife sprinting, smoke waits, rotations, push aborts, spray pacing, saves, virtual rifle drops, and rank-scaled combat movement (duck-peeking, A-D counter-strafing between bursts, and high-rank pre-contact shoulder-jiggles).
- `humanbots_slot` roster overrides and `humanbots_team_t` / `humanbots_team_ct` mixed stacks.
- Optional, rate-limited in-game teamchat.
- VAC-isolated NTFS hardlink sandbox support and Linux server installation.
- Compile-time `BotControllerApi` stub support for clean CI and contributor builds.
- Anti-cheater-filtered demo benchmarking workflow for rank calibration.

### Changed
- Refined personality and rank behavior defaults for human-like decisions.
- Clarified Release ZIP and source build layouts.
- Distinguished demo detonations from server-log grenade throws in benchmark documentation.

### Fixed
- HumanBots profile patch application and halftime rank reassignment behavior.
- Documentation inconsistencies around filters, install paths, personality count, and VAC isolation.

### Security
- Offline sandbox remains isolated from the real Steam CS2 installation.
- Launcher retains `-insecure +sv_lan 1` enforcement.
