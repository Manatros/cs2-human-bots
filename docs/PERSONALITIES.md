# Player Personalities & Mixed-Rank 5-Stacks

CS2 HumanBots ships with **19 distinct human-inspired player personalities** in `src/HumanBots/personalities.json`. You can add unlimited custom archetypes by editing JSON — no C# recompilation required.

## Core Design Principles
1. **Readable Playstyles:** Every bot draws a consistent personality at match start and keeps it for the entire match (with ±7% daily match form variance and small per-round jitter). Human players can learn who always peeks early, who holds long angles with an AWP, and who lurks late — and counter them.
2. **3 Styles per Role (`aggressive`, `neutral`, `defensive`):**
   - **Entry:** `entry_aggro` (W-Key / explosive opener), `entry_neutral` (Space Taker), `entry_defensive` (Contact Opener)
   - **AWPer:** `awper_aggro` (Flick AWPer / playmaking sniper), `awper_neutral` (Hybrid AWPer), `awper_defensive` (Turret AWPer)
   - **Rifler:** `rifler_aggro` (Aim Star / mechanical star rifler), `rifler_neutral` (Allrounder), `rifler_defensive` (Refrag Specialist)
   - **Lurker:** `lurker_aggro` (Flank Hunter), `lurker_neutral` (Silent Lurker), `lurker_defensive` (Late Rat)
   - **Support / Anchor:** `support_aggro` (Wildcard Force), `support_neutral` (Utility Enabler), `support_defensive` (Rock Anchor)
3. **Realistic Solo-Queue & Team-Player Archetypes (Weighted by Rank):**
   - `solo_hero` (**SoloQ Hero**): Ignores team calls (`ignoresTeamCalls: true`), breaks eco for Deagle/Scout/AK, hunts clips solo. Peaks in mid-ranks (`10k–18k`), 0% in `pro`.
   - `kd_baiter` (**K/D Baiter**): Very passive (`aggressionDelta: -30`), ignores team calls, plays strictly for stats/saves. Common in `5k–15k`, 0% in `pro`.
   - `tilt_forcer` (**Perma-Forcer**): Breaks almost every eco for P90/MP9/MAC-10/Deagle. Frequent in `5k–10k`, 0% in `pro`.
   - `igl_captain` (**Team Captain / IGL**): Strict team eco, prioritizes defuse kits, maximizes teamwork. Common in `20k–pro`.

## Adding Your Own Personality

Append a JSON object to `personalities.json`:

```json
{
  "id": "eco_deagle_god",
  "name": "Deagle Specialist",
  "role": "rifler",
  "style": "aggressive",
  "description": "Confident Deagle buyer on ecos with crisp pre-aim.",
  "skillDelta": 3.0,
  "reactionDelta": -0.015,
  "focusScale": 0.90,
  "aggressionDelta": 12.0,
  "teamworkDelta": -6.0,
  "ecoDisciplineDelta": -0.20,
  "ignoresTeamCalls": false,
  "prefersAwp": false,
  "prefersSmgs": false,
  "prefersKits": false,
  "weightLow": 0.6, "weightMid": 1.2, "weightHigh": 0.9, "weightPro": 0.2,
  "ctWeaponPref": ["m4a1_silencer", "deagle"],
  "tWeaponPref": ["ak47", "deagle"],
  "temperament": "team",
  "maxPerTeam": 2,
  "tiltAfterLosses": 0,
  "forceWeaponPref": ["deagle", "ssg08"],
  "ctForceWeaponPref": ["deagle", "ssg08"],
  "saveBias": 0.15,
  "dropBias": 0.20,
  "burstScale": 0.90,
  "smokePushChance": 0.35,
  "overRotateChance": 0.10,
  "stubbornAnchorChance": 0.20,
  "knifeSprintChance": 0.85
}
```

## v1.1 Personality Fields

| Field | Meaning |
|---|---|
| `temperament` | One of `"team"`, `"solo"`, `"baiter"`, or `"tilt"`. Non-`"team"` temperaments count against the team ego cap. |
| `maxPerTeam` | Maximum number of this personality assigned to one team (`0` = unlimited). |
| `tiltAfterLosses` | Consecutive round losses before the bot tilts (lower eco discipline, higher aggression; `0` = disabled). |
| `forceWeaponPref` | Optional weapon priority array (e.g. `["ak47", "ssg08", "deagle"]`) used when breaking eco / force-buying on T side (and CT if `ctForceWeaponPref` is omitted). |
| `ctForceWeaponPref` | Optional CT-specific override array for eco-break / force-buy weapons (e.g. `["m4a1_silencer", "ssg08", "deagle"]`). |
| `saveBias` | Higher values make post-plant saves (`>= 1300u` from bomb when outnumbered) more likely. |
| `dropBias` | Probability of virtually dropping a rifle to a broke teammate when flush with cash. |
| `burstScale` | Multiplier for burst/tap versus spray shot cap before pausing. |
| `smokePushChance` | Base probability to push through an active smoke rather than hold/wait. |
| `overRotateChance` | Probability of prematurely over-rotating on early distant contact. |
| `stubbornAnchorChance` | Probability of ignoring early contact calls and holding off-site. |
| `knifeSprintChance` | Probability of pulling knife after freeze-time to reach timings faster. |
| `crouchDuelScale` | Multiplier (`0–3`, default `1.0`) for rank-scaled combat crouch / duck-peeking during rifle/SMG duels. |
| `strafeDuelScale` | Multiplier (`0–3`, default `1.0`) for rank-scaled A-D counter-strafing and wide swings. |
| `jiggleScale` | Multiplier (`0–3`, default `1.0`) for high-rank pre-contact shoulder-jiggle peeks at choke range (`520–1050u`). |
| `fakePlayScale` | Multiplier (`0–3`, default `1.0`) for psychological micro plays (fake plant, fake defuse, fake reload, trigger discipline, smoke fade). |
| `clutchScale` | Multiplier (`0–3`, default `1.0`) for 1vX clutch focus tightening and composure. |
| `commChattiness` | Multiplier (`0–3`, default `1.0`) for realistic team callout frequency (higher for IGLs, lower for silent lurkers). |
| `skillBias` | Strong and weak sides on top of the role, e.g. `{"gameSense": 0.5, "spray": -0.5}`. `1` = the full strength of a talent in his rank. The total stays the same. Names: [SKILLS.md](SKILLS.md). |

Existing fields remain valid: `skillDelta`, `reactionDelta`, `focusScale`, `aggressionDelta`, `teamworkDelta`, `ecoDisciplineDelta`, `ignoresTeamCalls`, `prefersAwp`, `prefersSmgs`, `prefersKits`, rank weights, and team weapon lists.

## v1.1 Micro-Decisions

Personality fields do not guarantee identical decisions. The runtime combines them with rank, round economy, bomb state, teammate positions, and random match form.

- Knife sprints are fast but limited by `knifeSprintChance`.
- Smoke behavior may push through, hold, or wait with a timed hold; it cancels immediately on damage or close enemy contact.
- Rotations may over-rotate or remain as a stubborn anchor.
- Pushes can abort after losing trades or expected team support.
- Post-plant saving is controlled by `saveBias`.
- Weapon drops use `dropBias` and virtual team inventory rules for rifles.
- Fun strats are occasional for human tiers and remain `0%` for `pro`.
- Teamchat is controlled via `humanbots_chat 0|1|2`, native CS2 agent radio voicelines via `humanbots_voice 0|1`, and rare matchmaking all-chat via `humanbots_allchat 0|1`.

## Simulating Mixed-Rank Friend 5-Stacks

```text
humanbots_team_t p5k,p10k,p15k,p20k,p25k
humanbots_team_ct c_s2,c_gn2,c_mg1,c_dmg,pro
humanbots_roster
```
