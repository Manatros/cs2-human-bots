# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project follows semantic-style versioning for releases.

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
