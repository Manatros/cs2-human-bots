# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project follows semantic-style versioning for releases.

## [Unreleased]

## [1.6.0] - 2026-12-24

### Added
- AI voices over the team voice channel. 19 voices, several per personality, no two teammates share one. Everything runs on your computer (`docs/VOICES.md`, `humanbots_tts`).
- Site plans: every T round names a site, and the bots walk there. Fakes name both sites ("fake B, then we all go A"). They need the plugin CS2-Bot-Nav, which `installer/install_extras.ps1` downloads.
- Bots react to the round: they switch site when the first one is stacked, CTs rotate on known enemies, and a dropped bomb is fetched and brought to the called site.
- 460 new call lines and 14 conversations that say where, how many and what to do.
- `places.json` with the callouts of six maps. Bots say "short" or "window" instead of the names in the map file.
- HumanNades, a modified NadeSystem (AGPL-3.0). Grenades go to the last known enemy position, to the target of the plan, or to a common spot in preparation.
- `humanbots_senses fair|upstream`.
- `installer/install_extras.ps1`, `installer/voice_server.ps1`, `launch_offline.ps1 -Speech`.

### Changed
- Bots have a normal field of view (106 degrees) and normal hearing range. Before, CS2-Bot-Improver let them hear the whole map and notice every enemy at once.
- One caller per team makes most of the calls.
- Fake plants and fake defuses no longer depend on the real distance to an enemy, so they happen in normal rounds.
- Revenge grenades no longer aim at the exact position of a human attacker.
- More information calls per round, fewer vague ones.
- The plugin folder now needs `voices.json`, `places.json` and `Concentus.dll`.

### Known limits
- AI voices speak English only.
- Sneaking was measured with 23 approaches from behind per mode (1 noticed, 4 with the old senses). A bot can still turn around by itself, which happened in 6 of 23.
- CS2-Bot-Improver has its own fake defuse. Both can start at the same bomb.
- Site plans need CS2-Bot-Nav. On some maps bots miss single walking targets, most often on Nuke (55 of 247 targets in one match). They then play on as before.
- The T side is weak on Nuke in bot matches (4:20 in the last run). Inferno at pro rank ended 7:17 and 12:12.
- Voices were checked on a Windows listen server, not on a dedicated server with several human players.

## [1.5.0] - 2026-12-24

### Added
- New dialogue system: 5,595 English lines and 370 short conversations for 127 situations, from callouts and clutch talk to banter, all-chat and tilt.
- Bots react to each other: praise, blame for missing trades, ignored calls, bad stats, rivalries and making up again.
- Low ranks, mid ranks, high ranks and pros talk differently. Lines depend on personality, mood, score and what the bot has really seen.
- `dialogue/*.json` can be extended without recompiling. `tools/lint_packs.py` checks the files.

### Changed
- Tilt changes aggression, teamwork and eco discipline by at most 8 points (before: up to 18), and not at all for pros.
- Pistol rounds are recognized by round number instead of by money. This also affects what bots buy.
- Bots only name an enemy position they or the kill feed could know.
- The plugin folder now has a `dialogue` folder. Copy it together with `HumanBots.dll` when you update by hand.

### Known limits
- The new lines are English only. Players with another language see them in English.
- With an odd `mp_maxrounds` the second pistol round is not recognized.
- Voicelines and chat were not checked by a human player in a live match.

## [1.4.0] - 2026-12-23

### Added
- Bot chat and command replies in 16 more languages: German, Spanish, French, Italian, Brazilian Portuguese, Russian, Ukrainian, Polish, Czech, Turkish, Simplified Chinese, Arabic, Japanese, Korean, Indonesian, and Vietnamese (`src/HumanBots/translations/`).
- `humanbots_lang auto|<code>` and `!botlang`. `auto` follows each player's CounterStrikeSharp language, so players on one server can read different languages. A fixed code applies to everybody.
- `installer/launch_offline.ps1 -Lang`. The Windows launcher passes its own language to the match.
- `tools/check_i18n.py` also checks that all chat translations have the same lines and placeholders.

### Changed
- The plugin folder now has a `translations` folder. Copy it together with `HumanBots.dll` when you update by hand.

### Known limits
- Common slang (`ns`, `nt`, `gg`), map place names, usage hints, and server logs stay English.
- The translations were not checked by native speakers. Console replies were seen on a live server in German and Arabic; the chat of a human player in a live match was not tested yet. Corrections are welcome.

## [1.3.0] - 2026-12-23

### Added
- Team orders for human players: pings, radio site calls and chat commands (`!a`, `!b`, `!mid`, `!fake`, `!split`, `!eco`, `!force`, `!save`, `!drop`, `!auto`). A planted or dropped bomb overrides older orders.
- Match control from chat for the host or an admin: `!bots`, `!rank`, `!preset`, `!aimfeel`, `!chat`, `!voice`, `!allchat`, `!roster`.
- One-word presets (`friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq`), also as `humanbots_preset`.
- Windows launcher (`launcher/Launch-HumanBots.bat`) with map, rank and preset selection and a check that the Steam installation is untouched.
- Turn speed, view distance and view cone scale with rank and are restored on unload. `humanbots_aim_feel` adjusts them.
- Burst length and pause per weapon.
- CT helmet buys follow an estimate from visible information (round results, kill feed, guns seen or heard), never from the enemy's real money.
- Bots react to nearby sounds by raising their attention for a few seconds.
- `tools/rank_vpk_tuner.py` and an optional local LLM caller (`tools/llm_igl/`, off by default).
- READMEs in Simplified Chinese, Russian and Brazilian Portuguese.
- Short READMEs in 13 more languages under `docs/i18n/`: German, Spanish, French, Italian, Polish, Czech, Ukrainian, Turkish, Arabic, Japanese, Korean, Indonesian, and Vietnamese.
- The same 13 languages in the Windows launcher (`launcher/translations.json`), with right-to-left layout for Arabic.
- `tools/check_i18n.py`, run in CI, checks links, language bars, commands, and safety flags in every translated README.

### Changed
- View, movement, fire and weapon control go through one arbiter, so plants, defuses and grenades win over smaller plays.

### Known limits
- Turning away from flashes and pre-aiming corners need BotController functions that 0.9.2 (bundled with CS2-Bot-Improver 1.4.10) does not have. With 0.9.2 both stay inactive.
- Bots of `p20k` and above still land too many headshots against each other: 59% (`p20k`), 58% (`p25k`) and 67% (`pro`) in 2 to 3 matches each, against targets of 47-53%, 50-56% and 52-59%. The new turn-speed and view limits did not measurably change this.
- The fake reload never fired in 6 matches that counted reloads (66 reloads).
- Pings, radio calls and chat orders have not been tested with a human player in a live match yet.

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
