# GitHub Metadata

## About

Human-like, rank-calibrated CS2 bots with JSON personalities, mixed-rank 5-stacks, micro-decisions, and a VAC-isolated offline sandbox.

## Topics

- counter-strike-2
- cs2
- cs2-bots
- counterstrikesharp
- metamod
- bot-controller
- human-bots
- game-ai
- rank-calibration
- demo-analysis
- custom-maps
- grenade-lineups
- offline-gaming
- open-source
- vac-safety

## v1.1.0 Release Notes Template

```markdown
## CS2 HumanBots v1.1.0

### Highlights
- Human micro-decisions: smoke push/wait, rotation mistakes, push aborts, spray pacing, saves, and virtual weapon drops.
- Persistent mixed-rank 5-stacks across halftime.
- 19 JSON personalities with v1.1 temperament and behavior fields.
- Optional subtle teamchat via `humanbots_chat 0|1`.
- Fun-strat variety for human tiers; 0% in `pro`.
- Improved offline sandbox and dedicated-server documentation.

### Installation
- End users: download the Release ZIP; no .NET 10 SDK is required.
- Source builders: install .NET 10 and build with `dotnet build`.
- Windows offline: use `install_sandbox.ps1 -BotImproverDir "..."` and `launch_offline.ps1`.
- Dedicated servers: install Metamod:Source 2.x, CounterStrikeSharp, CS2-Bot-Improver, and this plugin.

### Console
- `humanbots_rank`
- `humanbots_team_t`
- `humanbots_team_ct`
- `humanbots_slot`
- `humanbots_chat`

### Safety
The offline setup is a VAC-isolated sandbox, not a zero-risk guarantee. It is limited to offline/LAN use and never modifies the real Steam CS2 installation. Before VAC-secured play, launch normal CS2 through Steam and verify the real installation has no addon or Metamod entry.

See `SECURITY_VAC.md` and `docs/RANK_BENCHMARKS.md`.
```
