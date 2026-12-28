# Setups, attacks and planned grenades

Every map with a file in `setups/` has default setups for the CTs, attacks for the Ts and the grenades that belong to them. Maps without a file play as before.

## What the bots do

**CT.** At the start of the round the team picks a setup. Every CT gets one place, walks there, stays and watches its angles. The places are filled in order of importance, so four or three players still hold both sites. A bot keeps its site for the whole match, an AWPer gets a long line, an aggressive player a forward place.

- After a while, or after a fight, a CT takes another place of the same area. Better ranks do it more often.
- If a site is empty because somebody died, the next one goes there: the middle first, then a site with two players. Low ranks often do not notice.
- The last CT of a site rotates only if he knows where the bomb is.
- Nobody leaves his site empty to throw a grenade at the start of the round.
- Grenades: at the start of the round (`open`), when a CT knows an enemy near an entrance (`contact`), and after the plant (`retake`).

**T.** The team picks an attack. Executes, splits and fakes need a call, so low ranks play them less often. A rush or a default is a habit and works without one.

- Every group walks to its meeting point. Whoever has a grenade to throw goes to his lineup.
- When the attack starts, smokes come first, then molotovs, then flashes. The team waits until the smokes are thrown, at most 5 seconds, and goes in about two seconds later. The throwers go in after that as well.
- In a default the players throw what lies near their meeting point (`nades` of the default). In a fake the players at the other site throw the grenades that land there, 5 to 9 seconds before the hit.
- A default turns into an attack on one site when somebody calls it.
- After the plant every T takes a place around the bomb. If somebody starts to defuse and they are close enough to hear it, they go for him.

A fight always comes first. Afterwards a bot still throws a planned grenade if there is time for it.

## What the rank changes

| | 3k | 5k | 10k | 15k | 20k | 25k and up |
|---|---:|---:|---:|---:|---:|---:|
| CT really goes to his place | 60% | 72% | 94% | 97% | 99% | 100% |
| Planned grenades of an attack that are used | 35% | 45% | 65% | 80% | 88% | 94% and more |
| Planned CT grenades in the first 20 seconds, per team | 4.0 | 4.5 | 5.4 | 6.0 | 6.2 | 6.3 to 6.5 |
| Planned grenades per player, if he has not bought more | 2 | 2 | 2 | 3 | 3 | 3 |

From an average of 9,000 Elo a team never sends both holders of a site away at the start of a round. Some planned grenades never fly, because of a fight or because he does not have this grenade: bots buy up to four in the freeze time, with the money that is left after gun and armour (`BuyRules.cs`). The plan is therefore a little above what people really throw.

**Where the numbers come from.** For Mirage, Dust 2, Inferno, Nuke, Ancient and Anubis the shares of setups and attacks, the places and the common grenades were counted in matchmaking demos. People throw 4.0 to 5.0 CT grenades in the first 20 seconds at every rank; the better ranks differ in place and timing more than in number. Nuke has the fewest rounds and the fewest places. There were no pro demos: every pro value is an estimate, and so are the chances for `contact` and `retake`, the `min` ranks and the discipline row above. The file for the airport map is made by hand.

## The file

```jsonc
{
  "map": "de_mirage",              // also used for longer names, e.g. de_mirage_night
  "spots": {
    "a_ticket": { "zone": "A", "pos": [-2040, -2030, -168], "look": [[-1200, -2400, -100]], "kind": "anchor", "min": 0 }
  },
  "ct": [
    { "id": "default_212", "kind": "default", "w": [60, 60, 55, 50], "slots": [["a_ticket"], ["b_van", "b_bench"], ["m_window"], ["a_stairs"], ["b_short"]] }
  ],
  "ct_nades": [
    { "id": "topmid", "type": "smoke", "target": [0, -700, -160], "radius": 250, "zone": "M", "when": "open", "at": [4, 9], "w": [0.05, 0.2, 0.4, 0.6] }
  ],
  "t": [
    { "id": "a_exec", "site": "A", "kind": "exec", "w": [5, 15, 25, 30], "stage": [[[100, -1600, -160]], [[900, -2200, -40]]], "go": [35, 60],
      "nades": [{ "type": "smoke", "target": [-1550, -1100, -160], "radius": 250, "need": true }], "hold": [[-1500, -2400, -150]] }
  ]
}
```

- `w` has four weights: below 9k, below 18k, below 29k, pro. Values in between are mixed, so there is no jump at the borders. For setups and attacks they are shares, for `ct_nades` chances from 0 to 1.
- `zone` is `A`, `M` or `B`. `min` is the lowest Elo that uses the place. `look`: the first point counts most.
- `kind` of a setup: `default`, `aggro`, `passive`, `stack_a`, `stack_b`, `anti_eco`. `kind` of an attack: `rush`, `exec`, `split`, `contact`, `fake`, `default`, `lurk`, `late`.
- `slots`: most important first. Every slot lists places in order of preference, all in the same zone.
- `go`: seconds after the freeze time. `stage`: one list of points per group.
- Grenades name a target, not a lineup. The plugin takes a lineup from the grenade files (`NadeSystem/grenades/<map>_<type>.json`) that lands within `radius` and that somebody can reach in time. `need`: the attack waits for this smoke.

`dotnet run` in `tests/SetupTests` checks all files. The server log names every entry it cannot use.

## Commands and log

```
humanbots_setups on|off             # off = as before
humanbots_setups start_t|start_ct   # only the team that starts on this side, for comparisons
```

`setup R7 ct=default_212 posted=5 posts=6 arrived=5 moved=1 gaps=0 t=a_exec kind=exec hit=- hit_nades=4 hit_smokes=3 ordered=6 sent=5 aborted=1`: setup and attack of the round, places given and reached, changes of place, filled gaps, and planned, thrown and given up grenades. Every five rounds the log shows what the movement code costs per tick.

Without BotNav nobody walks to a place. Without HumanNades there are no planned grenades.
