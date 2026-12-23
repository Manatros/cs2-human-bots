# Custom Map Playtesting & Grenade Training Guide

Stock CS2 maps ship with hundreds of hand-recorded utility lineups in `NadeSystem`, while custom Workshop maps start with zero. Without map-specific utility and human-calibrated aim, automated bot playtests produce misleading balance numbers (either aimbot-skewed duels or 0-grenade rush fests).

`tools/nade_trainer.py` evaluates and prunes existing `NadeSystem` JSON lineups from CS2 server logs using damage, enemy flash time, and a team-flash penalty. It does not generate geometric hotspot lineups. It is not a bundled map farm, does not ship a private map geometry dataset, and does not claim to contain prerecorded lineups for every Workshop map.

## Case Study: Custom Competitive 5v5 Defusal Map

*(Metrics documented as a real-world custom map workflow example; no map geometry or assets are redistributed in this repository.)*

1. **Problem Observed:** On an in-development custom 5v5 defusal map, initial bot runs showed only `0.32–0.98` utility damage per player/round (vs. `3.5–6.7` on `de_dust2`/`de_mirage`), and only `20 of 204` geometrically generated lineups were triggered in matches because key site and mid chokepoints lacked targeted HE/Molotov lineups.
2. **Data-Driven Grenade Evaluation (`tools/nade_trainer.py`):**
   - Parsed 1,000+ headless bot rounds on the custom map.
   - Matched every `threw <grenade> [x y z]` log entry to its `NadeSystem` lineup JSON.
   - Scored every existing lineup by empirical Bayes win-rate lift, enemy flash seconds minus `2x` team flash seconds, utility damage, and thrower survival.
   - Pruned harmful team-flashing lineups and generated rank-tiered subsets (`p5k` simple smokes only → `p25k` full execute/retake sets).
3. **Hotspot Lineup Expansion:**
   - Separately, an external research workflow clustered 4,668 real CT/T combat kill coordinates to identify holding spots and push chokepoints and generated `+126` hotspot lineups (`+43 HE`, `+46 Molotov`, `+37 Flash`). This is not a result produced by `nade_trainer.py`.
4. **Measured Result (`HumanBots` + Gen-3 Hotspot Lineups):**
   - Utility damage on the custom map jumped from `0.48` to **`5.81`** per player/round (`v0.2.0`/`v0.3.0`; `v1.1.0` overkill-free `p15k` live run measured `42.9% T`, `77.8 ADR`, `9.24 nades/rd`, `10.99s` enemy flash, `12.8 m` median duel).
   - Flash efficiency matched real human Premier demos (`10.01s enemy / 2.78s team` vs. real `de_dust2` 16k human demo `9.97s / 2.70s`).
   - Clean rank scaling across `p5k → p25k`: `2.07 → 8.37` nades/round and `9.6 m → 14.3 m` median duel distance.
   - The hotspot generation figures are case-study evidence from one custom map, not a guarantee for every Workshop map.

## Step-by-Step Workflow for Your Own Custom Map

1. Clone the repository and install the Python dependencies from the repository root:
   ```text
   pip install -r tools/requirements.txt
   ```
2. Run 5–10 headless bot matches with `log on; mp_logdetail 3; sv_logecho 1`. Organize each run as `<run_name>/server.log`, plus an optional `run.json`:
   ```json
   {"map": "...", "timescale": 3, "vanilla": false}
   ```
   If using `host_timescale`, add `+sv_cheats 1`; the log timestamp scale must match the run speed.
3. Report and evaluate existing `NadeSystem` lineups:
   ```text
   python tools/nade_trainer.py report --runs-dir <dir> --grenades-dir <path/to/NadeSystem/grenades>
   ```
4. Evolve a pruned/rank-tiered lineup set:
   ```text
   python tools/nade_trainer.py evolve --runs-dir <dir> --grenades-dir <path/to/NadeSystem/grenades> --out <out_dir>
   ```
5. Test across multiple human ranks (`p5k`, `p15k`, `p25k`, plus mixed 5-stacks) to see how your map plays for casual, average, and high-rank players alike.
