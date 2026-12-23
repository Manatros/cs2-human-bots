# Human CS2 Rank Benchmarks & Anti-Cheat Demo Filtering

Reference calibration data used by **CS2 HumanBots** (`src/HumanBots/HumanBotsPlugin.cs` and `personalities.json`).

**Evidence Separation:**
- **`[P]` Primary Demo Data:** Parsed directly from real CS2 `.dem` replays using `demoparser2` (`tools/demo_bench.py`) with overkill-free HP-tracked damage comparable to `tools/metrics_ext.py` (see Section 1 for grenade event differences).
- **`[S]` Secondary Telemetry (consulted 2026-12):** Aggregated public rank/role statistics from [Leetify](https://leetify.com/), [Refrag](https://refrag.gg/), [CSStats.gg](https://csstats.gg/), [SCOPE.gg](https://scope.gg/), [HLTV](https://www.hltv.org/), and [Bo3.gg](https://bo3.gg/). *Unofficial reference only — not affiliated with or endorsed by any listed platform.*

---

## 1. Anti-Cheater Filtering Rules (`tools/demo_bench.py`)

Public high-rank demo archives contain blatant rage/spinbot matches that distort real human benchmarks (e.g., 76% HS with 1.0 nades/round and 92% one-sided win rates). Legitimate high-rank demos are separated from obvious cheaters by excluding any demo matching:
1. `kills >= 12` AND `HS% > 78%`
2. `kills >= 10` AND `ADR > 155`
3. `kills >= 10` AND `K/D > 4.5`

Time-to-damage (TTD) is not exposed by demo events, so only these 3 statistical rules are applied. Excluded-player kills, damage, grenades, flashes, and rank contributions are removed; per-round team totals are then scaled back consistently when players are excluded.

These are the exact benchmark exclusion rules implemented in `tools/demo_bench.py`. Benchmarks derived from a public demo set must record the source demo and final included/excluded count. No exclusion rule proves that every remaining player is legitimate; it is a narrow filter for obvious statistical outliers.

Methodology differs by source: demo parsing counts grenade **detonations**, while server log analysis with `tools/metrics_ext.py` counts grenade **throws** (`threw`). The scripts therefore measure related but not identical grenade events.

---

## 2. Clean Primary Demo Measurements (`[P]`)

*Provenance (2026-12): 4 anonymized private Premier replays (`de_mirage` ×2, `de_dust2`, `de_anubis`; 0 players excluded by the 3-rule filter) plus 6 public replays from the Hugging Face `dkmgaming/cs2-demos` dataset (3 clean replays shown below; 3 obvious rage/outlier replays excluded). No player names, SteamIDs, or `.dem` files are stored in this repository.*

| Map | Median Rank | Rounds | HS % | Util Dmg / Pl / Rd | Trade % (≤5s) | Nades/Rd (CT / T) | Enemy / Team Flash (s) | 1st Kill | Duel (m) | Crouch % | Counter-Strafe % | Within-Lobby HS Spread |
|---|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---|
| `de_mirage` | ~11.6k Premier | 24 | 37.4% | 3.26 | 12.6% | 10.6 (4.1 / 6.5) | 3.1 / 2.4 | 16.7s | 13.1 m | 31.6% | 75.9% | 16.7% – 57.9% |
| `de_mirage` | ~13.7k Premier | 23 | 40.6% | 3.48 | 14.8% | 13.2 (7.8 / 5.4) | 10.1 / 2.4 | 17.8s | 15.5 m | 42.6% | 76.1% | 9.5% – 71.4% |
| `de_dust2` | ~16.0k Premier | 16 | 48.6% | 3.48 | 18.0% | 12.6 (6.1 / 6.5) | 10.0 / 2.7 | 13.5s | 13.9 m | 17.1% | 77.5% | 20.0% – 66.7% |
| `de_ancient` | ~19.1k Premier | 13 | 47.8% | 5.59 | – | 12.4 (5.9 / 6.5) | – | – | – | 18.5% | 65.2% | – |
| `de_dust2` | ~20.5k Premier | 14 | 41.9% | 3.09 | – | 12.5 (4.2 / 8.3) | – | – | – | 31.2% | 75.3% | – |
| `de_inferno` | Global Elite (18) | 15 | 39.1% | 13.45 | – | 13.1 (5.6 / 7.5) | – | – | – | 24.1% | 63.2% | – |

**Key Takeaways:**
- Even **16k–20k Premier and Global Elite** human matches average **42–55% HS** (never 70–85%).
- Real lobbies have wide internal skill/style spreads (15% HS AWPers alongside 65% HS star riflers).
- CTs and Ts throw roughly balanced grenade counts (~4–8 per side per round).

---

## 3. Target Rank Matrix (`Premier 5k–25k`, `Competitive S2–GE`, `Tier-1 Pro`)

| ID | Bracket | Target HS % | TTD (ms) `[S]` | Crosshair Err `[S]` | Counter-Strafe `[S]` | Nades / Rd | Economy & Utility Behavior `[S]` |
|---|---|---:|---:|---:|---:|---:|---|
| `c_s2` | Silver II | 25–32% | 680–820 | 14–18° | 45–58% | 0.5–2.5 | Chaotic force-buys, SMGs/P90/Deagle, rare kits |
| `p5k` / `c_se` | **Premier 5k** / Silver Elite | 29–36% | 600–720 | 12–15° | 50–65% | 2.0–4.5 | ~60% eco breaks, frequent SMGs, ~20% kits |
| `p10k` / `c_gn2` | **Premier 10k** / Gold Nova II | 36–42% | 500–600 | 9–12° | 65–75% | 4.5–8.0 | Mixed team ecos, basic smokes/flashes, ~45% kits |
| `p15k` / `c_mg1` | **Premier 15k** / MG1 | 42–48% | 430–500 | 7–9° | 75–85% | 8.0–12.0 | Solid team eco, AK/M4A1-S/AWP, standard executes |
| `p20k` / `c_dmg` | **Premier 20k** / DMG–LEM | 47–53% | 360–430 | 5–7° | 85–92% | 11.0–15.0 | 90% eco discipline, CT Kevlar-no-helmet vs AKs, kits |
| `p25k` / `c_ge` | **Premier 25k / Global** *(Human Cap)* | 50–56% | 300–380 | 3–5° | 90%+ | 13.0–17.0 | 95% eco discipline, coordinated retakes & utility |
| `pro` | **Tier-1 Pro** *(LAN Benchmark)* | 52–59% | 240–320 | 1.5–3° | 94%+ | 16.0–21.0 | 99% team eco, zero selfish trolls, crisp pro roles |
