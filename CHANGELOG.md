# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project follows semantic-style versioning for releases.

## [Unreleased]

## [1.8.0] - 2026-12-28

### Added
- **Unified ResourceArbiter (`ArbiterRules.cs`, `HumanBots.Arbiter.cs`):** Extended `BotResource` with `Jump`, `Crouch`, and `Throw`, added atomic multi-resource leases (`TryAcquireSet`) so objective/throw sequences never partially preempt, and added `humanbots_decision_log 0|1` shadow logging.
- **Team-Private Cleared-Room Memory & Sector Splitting (`TeamClearMemory.cs`, `HumanBots.Brain.cs`, `HumanBots.Corners.cs`, `CornerRules.cs`, `ViewRules.cs`):** Separated CT/T cleared-area cells with rank-scaled trust, threat invalidation, forward room clearing (no walking back-first into uncleared space), immediate release of passed/occluded corners, visible re-peek edge derivation when an enemy ducks behind cover, cover-aware hold spot validation (clear LOS + short retreat cover), teammate sector splitting at 11k+ (except confirmed last enemy), teammate angle-entry drop with rare rank-scaled startle misfire, and directional audio bearings for audible bomb plants.
- **Tactical C4, Clutch Gamble, Bomb Escape & Weapon Upgrades (`BombIntelRules.cs`, `HumanBots.Movement.cs`, `HumanBotsPlugin.cs`):** Fair CT dropped-C4 sight/delayed-call tracking (never reading global drop coordinates) with cover guards and empty-spot invalidation; occasional pre-plant CT 1vX clutch site gambles; T bomb-explosion escape to save economy when undefusable; and sight-verified safe weapon upgrades/drops.
- **Repeatable CS2 Trainer Drills (`TrainerCoach.cs`, `HumanBots.Trainer.cs`, `HumanBots.Orders.cs`):** Added `!drill peek|trade|retake|clutch|util|eco|hold|save <name>|load <name>|seed fixed|random|auto on|off|status|off` (`humanbots_drill`), strictly isolated from match knowledge, with deterministic fixed-seed vs random-seed opponent placement, team-verified saved starts, demo tick markers, and post-attempt coaching hints.
- **Early-Round T Opening Utility (`HumanBots.Setups.cs`, `NadeSystemPlugin.Decision.cs`):** Terrorists now throw early opening/anti-push smokes, molotovs, and flashes in the first 3–10s scaled by `Skill.Utility`.

### Fixed
- **Real Engine-Native Grenade Throws (`HumanNadeRules.cs`, `NadeSystemPlugin.Replay.cs`, `NadeSystemPlugin.Lifecycle.cs`):** Replaced artificial `SpawnProjectile` creation with real `CBaseCSGrenade` equip (`LockTarget.Slot4`), inverse-kinematics aim alignment (`ComputeThrowInput`), native pin-pull/release (`PinPulled`/`ThrowStrength`/`ThrowTime`/`JumpThrow`), `EventGrenadeThrown` confirmation, strict buy-zone/inventory enforcement (no conjuring unowned grenades after buy time), and centralized abort cleanup/refunds. Eliminates `Grenade has no weapon info!` engine warnings (`53 -> 0` in live Mirage tests).
- **BotAI Arcade Spin/Dodge Patch Cleanup (`HumanBots.Senses.cs`):** Reverted 5 additional A/B-proven `BotAI` dodge/approach patches (`13/13` fair patches reverted), cutting `pathfinder` standing turns by ~67% and `still_spin` roughly in half in controlled A/B tests.
- **Multi-Rank Flick & First-Shot Calibration (`LookPhysics.cs`):** Tuned flick travel speed, `Reaction` factor, and `LongestAim` (`0.38s -> 0.26s`) against identical 64 Hz human-vs-bot Mirage benchmarks (human `375 ms` / flick `469 ms`; bots now scale cleanly `p5k 875 ms -> p15k 477 ms (flick 516 ms) -> p25k 313 ms` while keeping `<3°` overshoot on 175° turns).
- Keep the last clear angle briefly after losing sight. Discard blocked angles and interrupt on damage or objective actions.
- Preserve personal observations in calls, expire reports from observation time, and share the selected contact with HumanNades. Count calls use observed places.
- Preserve natural voice pitch and intonation. Regenerate cached speech with the new audio chain.
- **High-rank reaction speed & aim feel (`LookPhysics.cs`, `HumanBots.Brain.cs`, `HumanBots.Visibility.cs`, `GazeRules.cs`, `HumanBots.CombatIntel.cs`):** Removed the overdamped look-spring plateau at 20k–Pro while keeping zero orbital spin on 175° turns; widened the first-shot fire cone by rank `AimFocusInitial` so bots no longer freeze waiting for `<2°` while aiming off-center; cut `LongestAim` from `0.85s` to `0.26s` and eliminated post-arrival double click waits; stopped mid-spray recoil pull-down and glass/penetrable-cover traces from cutting rifle bursts short; tightened `Trail` direction lag and `GazeGate` path-turn lockouts so crosshair placement stays forward around corners.
- **Self-molotov & self-HE suicides (`HumanNadeRules.cs`, `NadeSystemPlugin.*.cs`, `HumanBots.Movement.cs`, `HumanBotsPlugin.cs`):** Added self/teammate landing safety checks, tighter 52u hand radius, and a 64u forward wall-clearance check before releasing molotovs or HEs; added active fire-escape movement and 7.2s burning-goal avoidance on `inferno` damage so bots immediately step out of flames instead of standing still in `BotNav` holds.

### Changed
- **Post-plant & fake-defuse reactions (`DefuseRules.cs`, `HumanBots.Setups.cs`, `HumanBots.Movement.cs`):** Every alive T bot within hearing range (1350u) now reacts to defuse sounds on all maps (not only bots in `afterplant` posts), mixes crisp bomb checks with rank-scaled anti-fake patience on tap #1, pushes fast on tight C4 or tap #2, and retreats back to cover after confirming an empty bomb (fake defuse). Raised high-rank CT fake-defuse odds when threat and time allow.

### Known limits
- Disabling the optional `BotState` plugin is recommended for human-like air posture (`air_duck` drops from `4.99%` to `0.01%`), while `BotAimImprover` must stay enabled for realistic headshot rates.
- `!drill` saved starts and interactive trainer repetitions were verified offline (unit tests) and have not yet been played through in-game by a human player.
- HumanNades `1.3.0` and HumanBots `1.8.0` should be updated together for the extended `bot_nades_tell` observation payload.

## [1.7.0] - 2026-12-28

### Added
- **HumanSkins** (`src/HumanSkins/`, AGPL-3.0 fork of CS2-Bot-Randomizer): separate optional companion plugin assigning fixed rank-weighted weapon, knife, glove, and agent inventories per bot name, seed, and rank (`bot_skins_rank`, `skin_ranks.json`, realistic wear and StatTrak). Low ranks can still occasionally own expensive skins while higher ranks skew upward. Wired into `installer/install_extras.ps1`, `installer/install_sandbox.ps1`, `installer/install_server.sh`, and CI release zips.
- **Voice orders** (`HumanBots.VoiceOrders.cs`, `VoiceOrderRules.cs`, `installer/voice_orders.py`): speech-command pipeline with confirmation replies.
- **Nav-graph opponent prediction** (`NavGraph.cs`, `HumanBots.NavPrediction.cs`, `Anticipation.cs`): predicts where a last-known opponent can walk along the NAV graph and pre-aims upcoming corners.
- **Visibility gating** (`HumanBots.Visibility.cs`, `VisibilityRules.cs`): prevents bots from spotting or shooting through closed doors, elevators, or thin walls.
- **Weapon & knife inspection** (`InspectRules.cs`, `HumanBots.Equipment.cs`): occasional rank- and personality-weighted inspects when no enemy is in sight.
- **Role-differentiated opening timing** (`SetupRules.OpeningWait`, `PostBonus`, `ThrowRoleCost`): Entry, Support, Lurker, and Anchor roles separate naturally at round start.
- **Defuse reliability** (`DefuseRules.cs`, `HumanBots.Defuse.cs`): bots follow through on called defuses instead of repeatedly aborting (defuse rate per plant rose from ~1–2% to 22–34% in live multi-map tests).
- `humanbots_airmove forward|human|off`: speed of bots in the air. `forward` (default) keeps only the push in the direction they look, `human` allows nothing a player could not do, `off` leaves everything to BotState. Offline tests only, not played yet.
- Log line `brain view: floor_fixed=... behind_wall=... air_mode=... air_back=... air_other=... air_knocks=...`.
- Default setups for the CTs: who holds A, middle and B, from which place, and which angles he watches. From about 9k no site stays empty at the start of a round. Better ranks use better places, change them more often and leave less often ([docs/SETUPS.md](docs/SETUPS.md)).
- Attacks of the Ts with meeting points, planned smokes, molotovs and flashes, and places after the plant. Rushes, defaults, executes, splits, contact plays and fakes are played as often as the file of the map says for the rank.
- Grenades that belong to a plan are really thrown: the bot walks to the lineup, looks the right way and throws. CTs do the same at the start of the round, when they know an enemy at an entrance, and for the retake.
- An attack waits up to 5 seconds until its smokes are thrown. The throwers follow a moment later. A fake throws its grenades at the other site first. When the round time runs out, everybody goes.
- After the plant the Ts nearby go for a CT they notice defusing.
- `setups/<map>.json` holds all of this per map and can be edited. Maps without a file play as before.
- `humanbots_setups on|off|start_t|start_ct`, and one log line per round: `setup R<n> ct=... t=... ordered=... sent=...`. Offline tests in `tests/SetupTests`.
- HumanNades: `bot_nades_throw <slot> <lineup id> [reason]`.
- Bots watch the angles where they expect somebody. They react faster when he comes from there and slightly later when he comes from somewhere else, so unusual positions, flanks and re-peeks pay off ([docs/SKILLS.md](docs/SKILLS.md)).
- Skill profiles: twelve skills per bot with strong and weak sides. Everybody in a rank has the same total, high ranks have nearly all skills at the top. `skillBias` in `personalities.json` adds own sides, `humanbots_skills` shows them.
- Learning: common angles per map from real contacts (`angles/<map>.json`), and what these opponents did in this match.
- Bots leave places where they were seen, prefer unusual ones, and walk silently when they know somebody is close.
- `humanbots_brain on|off|start_t|start_ct` and `humanbots_brain_log`. Offline tests in `tests/BrainTests`.
- `humanbots_hear_<low|mid|high|pro>_<step|gun|error>`: footstep range, gunfire range and position error per rank group (server console).
- Offline tests for the hearing rules (`tests/HearingTests`).
- `humanbots_comms rank|full` and `humanbots_comms_scale 0.0..2.0`. `full` brings back the call density of v1.6.0.
- `humanbots_temper 0.0..2.0` (and `!temper`): scales rank-based tilt and selfish acts (`0` = off).
- Rank-based tilt and poor low-rank teamplay (`TemperRules.cs`, `HumanBots.Temper.cs`, `dialogue/temper.en.json`): separate anger budget, real-cause checks, and selfish acts (force buy, refused bot-to-bot drop, solo push, baiting, stubborn no-rotate, careless knife sprint, early save) with human orders always respected and Pro completely composed.
- Log lines for temper: `temper R<n> side=... bot=... level=... mood=... act=... cause=...` and `temper_round R<n> side=... level=... lines=... acts=...`.
- Calls for further contacts and for sounds ("steps B", "shots mid"), and vague lines for beginners ("help", "he one shot"). About 200 new lines.
- `docs/INFORMATION.md`: hearing and communication per rank, and what the numbers are based on.
- Offline tests for the dialogue engine and a match simulator (`tests/DialogueTests`).
- One log line per team and round: `comms R<n> side=... level=... plan_called=... info=...`.
- One startup warning when the BotAI game data for fair senses is missing.
- The server log shows every five rounds what the plugins cost: time per server tick in fights and outside, late ticks, the most expensive handlers and pauses of the .NET runtime (`cost quiet`, `cost fight`, `cost handlers`, `cost gc`).
- Recorded voices: eight natural voices from files in `voicebank/`. Nothing is computed during the game (`docs/VOICES.md`, `tools/voicebank.py`).
- Easter egg: two joke voices, rarely (`humanbots_tts egg`).
- Live speech: bots speak in six tones: calm, firm, urgent, hyped, annoyed and quiet. Speed, loudness and melody follow the situation and the mood of the bot.
- Up to three recordings per line, so a repeated call does not sound like a copy.
- `humanbots_perf`: late server ticks, late ticks while speech is made, and the cost of each part of the plugin. One log line per round.
- `voice_server.ps1 -Model` and `-Threads`.

### Changed
- Combat crouches wait for the bot to slow down and finish strafing or braking. After a flash, ducking is a fallback when a sidestep did not start. Failed attempts block retries for half a second.
- Buy calls (`BuyRules.Classify`) count 4 of 5 rifles as a full buy rather than a force buy; `eco.drop_beg` checks intended buys rather than only freeze-end state.
- CT stack checks (`AllowGamble` and economy sanity check) include saved primary rifles from the prior round (capped at $2,900) so rifle teams with low cash do not call a gamble stack.
- Footstep and gunfire sound calls (`CommHearing`, `HearingRules.HeardSound`) fire reliably again with rank-scaled position error and no shared telepathy.
- Standing jump frequency reduced from 83.7/10 min (58.1 standing) to 48.4/10 min (9.4 standing, close to human demos at 43.2/4.3); stuck bots hold yaw instead of spinning in place while blocked.
- Every bot hears for itself, according to its rank. Low ranks only get alert from close shots, mid ranks place close gunfire roughly, high ranks also hear footsteps, 25k, LEM, Global and pro hear best. Heard positions are never exact. HumanNades uses the same values.
- Bots talk according to their rank. Before, every rank said 5 to 6 lines per round. In the simulator a silver team now says less than one, a 15k team about 3 and a pro team 6 to 7. In a mixed stack the better players do the talking.
- A bot decides once per enemy whether it calls him, and nobody repeats what a teammate just called.
- Low ranks often have no called plan. Then nobody talks about one, and everybody plays his own round. Orders from human players always count.
- Teammates react only to calls that were really made and name a place.
- Calls use only what the speaker knows: no place for an enemy it did not see, health from its own hits or from a teammate's call, and the site of the bomb only if a CT can tell.
- Sounds from another floor carry half as far. Shift-walking and crouching are silent.
- Holds, saves, knife sprints, fake reloads and burst pauses use known enemies instead of real distances.
- A bot hit or killed by an enemy it did not see only gets a rough position.
- Bots buy real grenades in the freeze time, up to four, from the money that is left after gun and armour. Number and types follow 37 real Premier matches. Before, every grenade was paid at the moment of the throw, so nobody ever carried one.
- AWPs are bought more often. A rich AWPer changes back to it, and a team without one sometimes gets one.
- At low ranks the random grenades are no longer switched off for most rounds. Real players at 5k and 10k throw almost as many as at 15k.
- HumanNades plays by the rules of a player: limits of the bag, time to draw and switch back, and the bot stands at the place where the grenade starts. Teammates can be blinded.
- The speech server runs with one thread, 8 bit weights and a small voice model. It needs about 110 MB instead of 750 MB. Run `installer/install_extras.ps1` once to download the model (about 190 MB). Until then the large model is used, also with one thread and 8 bit weights.
- New sound chain: clearer highs, even loudness, no long gaps inside a sentence, a milder headset effect.
- Livelier voices come first in `voices.json`, pitch shifts are smaller.

### Fixed
- Standing bots turned all the way around 7 to 8 times a minute, people 1.2 to 1.7 times. The largest part was the turn into the direction of a jump, repeated on every try of a stuck bot. He turns there once in 12 seconds now, and habit or a changing way do not turn him around twice in a row. Enemies and news still turn him at once. Offline tests only.
- A bot that stands with a wall right in front of him turns up to 45 degrees to an open line, and skips learned angles that are behind a wall from his place. New in the log line `brain view:`: `air_turns`, `air_kept`, `wall_fixed`, `wall_angles`. Offline tests only.
- HumanNades: no flash that blinds the own team or the thrower more than it is worth, checked before the throw and again before the release (`flash held` in the log, orders answer `result=team_in_flash`). Offline tests only.
- Bots do not fly backwards out of a standing jump any more. BotState pushed them to 215 units per second along the view axis, a player reaches about 30 in one direction. The kick that frees a stuck bot becomes a step with his own keys while he is in the air.
- A bot aimed at the exact spot of an enemy only a mate could see, straight through the wall, and better ranks did it more often. Now he watches an open line close to that spot, or keeps his angle. Noises behind walls work the same way.
- Bots change their angle much less while holding. The dice were rolled ten times a second, now about once per dwell time. Where a bot stops, he turns once to the angle he expects somebody from, then at most two far looks a minute without news and four with news.
- Every look of the brain stays near head height, by rank at most 2 to 9 degrees below it. Points at his own feet are replaced at once. Real differences in height still count.
- Without a reason to look somewhere, a standing bot prefers the nearest open line within 45 degrees over the wall in front of him.
- Bots that turned around all the time while they held an angle or stopped after a run. They looked along every small step, jumped between ideas, and the game's own look-around took over in between. Far turns now need a reason and time since the last one (`GazeRules.cs`). `brain turns:` in the log counts who turned the view.
- The view swung past its target and around again at high ranks, because the look spring of the bot profiles had too little damping (`LookPhysics.cs`).
- Bots that ran up and down in front of a ledge they cannot climb, for example three CTs under A on Dust2 for up to 70 seconds. After 5 seconds they take another place, and nobody is sent to the old one again on this map (`loop:` in the log).
- A bot no longer stops a turn halfway and starts it again a moment later.
- After a buy order of a human the bots buy grenades too.
- Bots that could not reach the exact point of a planned grenade waited there and gave up. After a second they now throw from where they stand.
- Bots with a knife in the hand walked silently at the start of the round (130 instead of 250 units per second), because the game's own bot AI holds the walk key then. They run now, and keep the knife out about as long as people do (5 to 10 seconds, above 18,000 Elo 6 to 12).
- Single long freezes at the first round start (about 300 ms) and in the first fight of a match (50 to 70 ms), measured on a dedicated server. .NET compiled the plugin code on its first use; both plugins now do that in the background while loading (`warm-up:` in the log).
- After a hitch the rest of a sentence no longer goes out in one burst.
- The game stuttered when a bot started to talk. The speech server took 4 to 6 processor cores for every new sentence.

### Known limits
- Live dedicated-server bot-vs-bot tests verified 96 rounds across 4 maps (Airport, Dust2, Mirage, Inferno; 0 exceptions, 50.0% CT win rate, 11 defuses, 107 heard_steps + 53 heard_shots calls). HumanSkins, voice orders, and weapon inspect animations were verified offline (`SkinTests` 5.48M checks, `SpeechTests` 242 checks, `SetupTests` 6,665 checks) and have not yet been verified interactively by a human player in a live client.
- Occasional short yaw oscillation can still occur when the game's native bot AI steps back and forth on a micro-ledge without tripping `IsStuck`.
- These rules cover HumanBots and HumanNades. The game's own bot AI still reacts to sounds in the normal range at every rank.
- The communication and skin-rank distribution values are estimates documented in `docs/INFORMATION.md` and `src/HumanSkins/skin_ranks.json`.
- The new commands `!comms` and `!temper` and the help line for them are not translated yet.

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
