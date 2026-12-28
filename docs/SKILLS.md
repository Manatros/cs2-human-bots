# Skills, Expectation and Learning

Players of the same rank are not equally good at the same things, and nobody reacts equally fast to everything. This page describes how the bots copy that.

**The numbers are estimates.** We found no public measurement of single skills per rank. The rank values behind them were calibrated against public match statistics ([RANK_BENCHMARKS.md](RANK_BENCHMARKS.md)), the split into skills was not.

## Twelve skills

| Skill | What it changes |
|---|---|
| Aim | precision and mouse control in a fight |
| Reaction | time from seeing to acting |
| Tapping | precision of the first shots, pauses between them |
| Spray | recoil control in long bursts |
| Movement | counter-strafes, jiggles, wide swings, crouches in a duel |
| Crosshair | how exactly the crosshair waits at the right place, and at which height |
| Game sense | how many angles he has in mind, how many common angles of the map he knows, how long he remembers an enemy |
| Positioning | leaves places where he was seen, prefers unusual ones |
| Utility | turns away from flashes, buys and carries more grenades, throws planned ones |
| Teamplay | stays together, trades |
| Composure | how much of the rest is left when he is surprised or the last one alive |
| Learning | how fast he adapts to these opponents |

Every level goes from 0 to 100 and stands for "as good at it as the average player of rank X". The game values of that rank are then used for this skill.

## Same budget, different players

Each rank has a budget: the weighted sum of all levels. Every bot of a rank gets the same sum, spread differently. One or two skills stand out, as many are missing, and roles push in their direction (an AWPer waits well and sprays badly, a lurker plays alone and thinks a lot). Whatever is added on one side is taken away on the others.

| Elo | Average | Best skill | Worst skill | Skills at 80 or more |
|---:|---:|---:|---:|---:|
| 3000 | 15 | 30 | 4 | 0% |
| 5000 | 23 | 41 | 6 | 0% |
| 10000 | 41 | 62 | 20 | 0% |
| 15000 | 57 | 77 | 37 | 3% |
| 20000 | 72 | 87 | 56 | 19% |
| 25000 | 85 | 94 | 75 | 81% |
| 32000 (pro) | 95 | 98 | 91 | 100% |

Averages of 2000 rolled bots per rank (`tests/BrainTests`). So a 5k bot can have one side that a 10k player would be happy about, and a pro has no real weakness left, only a favorite.

Personalities can add their own sides in `personalities.json`: `"skillBias": { "gameSense": 0.5, "spray": -0.5 }`. `1` is the full strength of a talent in that rank. It costs budget somewhere else.

`humanbots_skills` prints the profile of every bot.

## Expectation

Every bot keeps one (beginner) to five (pro) angles in mind. They come from:

1. **What he knows now:** enemies he saw, heard or was told about, on the way back to him. This fades within 2 to 6 seconds.
2. **What is common on this map:** see "Learning".
3. **What these opponents did before:** angles where he met them or died to them in this match.

He looks at the most likely one and checks the others in between. People turn their view far (more than 60 degrees) about four times a minute while they stand and seven times while they run, so the bots have a limit too (`GazeRules.cs`): a far look around every 25 to 50 seconds, news every 4 to 7 seconds, and an enemy he just saw at once. On the run he looks where he goes. Then somebody appears:

| Contact | When | Effect |
|---|---|---|
| Expected | he had the angle in mind and the crosshair was close to it | reaction time down by up to 35%, better first shot |
| Known | he had it in mind but looked elsewhere, or somebody walked into his crosshair | normal |
| Surprise | he never thought of it | up to 170 ms (beginner) or 70 ms (pro) later, worse first shot |

This never uses positions nobody noticed. It works against bots and against you: an odd angle, a flank or a second peek from another place gives you real time, and the same angle every round costs you.

## Mind games

- After a kill or a lost fight a bot with good positioning often moves to another place that watches the same area.
- He leaves places where these opponents met him before, and prefers places where few players stand.
- He walks silently when he knows that somebody is close.

A team plan, an execute and the bomb always come first.

## Learning

- **In a match:** every bot remembers for itself where it met these opponents, faster with a high Learning skill. Old rounds fade, a side swap clears it.
- **Over many matches:** real first contacts are collected per map in `angles/<map>.json` in the plugin folder, for all bots together. A bot knows the more common angles first, and how many depends on its game sense. On a new map the bots know nothing and learn it while playing. Delete the file to start again.

## Commands

```text
humanbots_brain on|off           # off = as before: everybody at the average of his rank, no expectation
humanbots_brain start_t|start_ct # only the team that starts on this side, for comparisons
humanbots_airmove forward|human|off # speed in the air, forward = no backward launches
humanbots_brain_log 0|1          # log every contact, first shot, kill and change of place
humanbots_skills                 # strong and weak sides of every bot
```

Every six rounds the server log shows a summary: `brain stats: contacts=... expected=... known=... surprise=...`.

## Limits

- The look-at control uses fields of the game's bot class that are not documented. The plugin checks the layout at the start. If a CS2 update changes it, the bots stop watching angles and the log says so. Everything else keeps working.
- Fights themselves are still played by the game's bot AI with the values above.
