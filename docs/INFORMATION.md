# What Bots Know and What They Say

Every bot acts on what it saw or heard itself, on what it noticed on the radar, and on what a teammate called. How good its ears are and how much it talks depends on its rank.

**These numbers are estimates.** We found no public source that counts callouts per round and rank. The values were chosen so that a team sounds like its rank, and they were measured only with the offline simulator of this repository, not with recordings of real matches.

Two sources point in the same direction, both weakly:

- Eldadi & Tenenbaum (2025) compared the communication of expert and non-expert CS:GO teams. Experts made about 35% more statements. We only saw the abstract and search snippets. The full text was not checked.
- Coaching guides teach short calls with place, number and intent, and describe silence or late, vague calls as a typical problem of low ranks. That is experience, not a measurement.

## Hearing

Ranges in game units, for a sound on the same floor. From another floor it carries half as far. Shift-walking and crouching are silent. "Error" is the largest distance between the real and the believed position.

| Ranks | Steps | Gunfire | Error | What the bot learns |
|---|---:|---:|---:|---|
| `c_s2`, `p5k`, `c_se`, `c_gn2` | 0 | 900 | 600 (only after a hit) | Gunfire makes it alert. It never knows where the sound came from. |
| `p10k`, `c_mg1` | 0 | 1400 | 400 | Rough place of close gunfire. |
| `p15k`, `c_dmg`, `p20k` | 600 | 2200 | 250 | Place of steps and gunfire. |
| `c_lem`, `p25k`, `c_ge`, `pro` | 1000 | 2200 | 120 | The same, further away and more exact. |

Change them with `humanbots_hear_<low|mid|high|pro>_<step|gun|error>`.

## Talking

| Level | Ranks | Says a contact | Info lines per bot and round | Round has a called plan | Notices an enemy on the radar | Acts on a call | Needs | Calls per team and round (goal) | Simulated |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Silent | `c_s2`, `p5k` | 6% | 1 | 10% | 10% | 25% | 3.0 s | 0 to 0.8 | 0.47 |
| Sparse | `c_se`, `c_gn2`, `p10k` | 20% | 1 | 30% | 25% | 45% | 2.2 s | 0.5 to 1.8 | 1.60 |
| Basic | `c_mg1`, `p15k` | 42% | 2 | 60% | 50% | 65% | 1.5 s | 1.5 to 3.2 | 2.91 |
| Good | `c_dmg`, `p20k` | 65% | 3 | 85% | 75% | 80% | 1.0 s | 2.5 to 4.5 | 4.36 |
| Strong | `c_lem`, `p25k`, `c_ge` | 82% | 3 | 95% | 90% | 90% | 0.7 s | 3.0 to 5.5 | 5.47 |
| Pro | `pro` | 95% | 4 | 100% | 97% | 97% | 0.4 s | 4.0 to 7.0 | 6.54 |

"Calls" are information and plan lines, without banter. "Simulated" is the average of twelve offline matches per rank (`tests/DialogueTests`). The simulator guesses how often enemies are seen and heard, so real matches will differ.

How the values are used:

- **The speaker's rank counts.** In a mixed stack the silver player stays quiet and the level 10 players talk.
- **One decision per contact.** A bot decides once whether it shares an enemy. It does not try again until it succeeds. After 15 seconds without a sign of him, he is a new contact.
- **No echo.** A teammate does not repeat a position that was called within the last 8 seconds.
- **Caps.** The caller gets one more information line from Basic on. Each team also has a cap that follows the level of the players who are still alive.
- **No call, no plan.** Half of the chance comes from the caller, half from the team average. Without a call nobody mentions a plan, there are no roles and no common site, and everybody plays his own round. Orders from human players always count as a call.
- **Beginners are vague.** Silent bots, and Sparse bots in about half of the cases, say "help", "he one shot" or "B!!" instead of callouts, counts and damage.
- **Banter shrinks too**, so a quiet team does not fill the silence with jokes.

## Truth

- `{place}` of an enemy is only said if the speaker saw him, at most 2 seconds ago. Otherwise the line has no place ("never saw him").
- A sound is called as a sound: "steps B", "heard shots mid". Never a number, and only by ranks that can tell where it came from.
- Health and damage are the speaker's own hits or what a teammate said, not the sum of all hits.
- The site of a planted bomb is only called if a CT is close enough to hear it, or knows somebody there.
- Teammates learn from a line only when it was really said and names a place. Then each of them decides once, with the chance in the table, whether he acts on it.
- A vague "B!!" is worth the same to teammates as an exact call. That is a simplification.

## Tilt and poor teamplay

Low-rank lobbies are quiet on callouts, not quiet overall. Frustration, blame and selfish play scale the opposite way from callouts: common at low ranks when things go wrong, dry sarcasm at high ranks, and none at pro rank.

**These values are estimates**, calibrated in the offline match simulator (`tests/DialogueTests`).

| Level | Ranks | Anger gain | Decay / round | Angry lines (lost round, sim) | Angry lines (2+ wins, sim) | Selfish acts / team / round (cap) | Cooldown (rounds) |
|---|---|---:|---:|---:|---:|---:|---:|
| Silent | `c_s2`, `p5k` | 1.35× | 0.80× | 0.81 | 0.09 | 2 | 3 |
| Sparse | `c_se`, `c_gn2`, `p10k` | 1.25× | 0.90× | 0.74 | 0.06 | 2 | 3 |
| Basic | `c_mg1`, `p15k` | 1.10× | 1.00× | 0.42 | 0.10 | 1 | 4 |
| Good | `c_dmg`, `p20k` | 0.90× | 1.25× | 0.07 | 0.02 | 1 | 6 |
| Strong | `c_lem`, `p25k`, `c_ge` | 0.70× | 1.60× | 0.02 | 0.01 | 1 | 8 |
| Pro | `pro` | 0.00× | 2.00× | 0.00 | 0.00 | 0 | — |

Rules:

- **Own budget.** Anger and blame have their own per-round budget, separate from callouts and banter, so low ranks stay sparse on information without losing tilt.
- **Real causes only.** A bot never complains or acts out without a recorded trigger (missed trade, baiting, team damage/flash/kill, dying alone, broken eco, lost clutch, no plant, losing streak, whiff, bad stats). Winning teams cool down quickly.
- **Selfish acts.** An annoyed or tilted bot with a cause may force-buy on a team eco, refuse a bot-to-bot drop, solo-push off the plan, bait teammates, refuse to rotate on CT, run carelessly with the knife, or save early. Callers (`igl_captain`) do not act out; human orders (including `!drop`, `!eco`, `!save`, `!a`, `!b`) and mood recovery end active acts. No intentional teamkills.

## Commands and log

```text
humanbots_comms rank         # by rank (default)
humanbots_comms full         # every rank talks as much as in v1.6.0
humanbots_comms_scale 1.0    # 0.0 to 2.0, multiplies calls, their caps and called plans, not banter
humanbots_temper 1.0         # 0.0 to 2.0, multiplies rank-based tilt and selfish acts (0 = off)
```

All apply from the next round. `full` only changes how much is said. Hearing, call reactions and rank-based tilt still depend on rank (use `humanbots_temper 0` to turn tilt off).

At the end of each round the server log has one comms line and one temper line per team, plus one line whenever a selfish act starts:

```text
[HumanBots] comms R7 side=CT level=Good plan_called=1 info=3 plan=2 other=0 banter=1 heard_calls=9 reactions=7
[HumanBots] temper R7 side=T bot=Rip level=Silent mood=Tilted act=solo_push cause=no_trade
[HumanBots] temper_round R7 side=T level=Silent lines=2 acts=1
```

`heard_calls` counts teammates who had to decide about a call, `reactions` those who act on it. Banter after the end of a round is counted in the next line.

The rules are in `src/HumanBots/CommsRules.cs`, `TemperRules.cs`, `HearingRules.cs` and `TeamKnowledge.cs`.
