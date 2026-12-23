"""Parse real human CS2 .dem files with demoparser2 and extract exact behavior metrics comparable 1:1 with metrics_ext.py.

Extracts: map, detected player ranks (Premier/Comp), T win%, plant%, defuse%, HS%, ADR, utility dmg,
nades/rd (CT vs T by type), enemy vs team flash duration, trade% (<=5s), first kill time, duel distance,
round length, plant time, counter-strafe rate (speed < 45 u/s at kill), crouch-kill%, and teammate spacing.

Anti-cheater filter (on by default, --no-filter disables it). Per demo, a player is excluded if any of
these three rules matches:
  1. kills >= 12 and HS% > 78
  2. kills >= 10 and ADR > 155
  3. kills >= 10 and K/D > 4.5
Excluded players' kills, damage, grenades, flashes and ranks are dropped; per-round team totals are
scaled back to 10 players. Only their number is reported.

Damage: each player_hurt dmg_health is clamped to 0..100 and to the health the victim has left in that
round (100 at round start), so overkill never inflates ADR or utility damage.

Usage:
  python tools/demo_bench.py <demo_or_dir_or_glob> [--json] [--no-filter]
"""
import argparse
import collections
import glob
import json
import math
import statistics
import sys
from pathlib import Path

import pandas as pd
from demoparser2 import DemoParser

UTILITY_WEAPONS = {'hegrenade', 'inferno', 'molotov', 'incgrenade', 'flashbang', 'smokegrenade'}


def present(*vals):
    """True if no value is None/NaN/NA."""
    return all(v is not None and not pd.isna(v) for v in vals)


def is_cheater(kills, hs_pct, adr, kd):
    return ((kills >= 12 and hs_pct > 78)
            or (kills >= 10 and adr > 155)
            or (kills >= 10 and kd > 4.5))


def health_damage(taken, key, raw):
    """Health actually removed by one hit; ``taken`` sums it per (round, victim)."""
    dmg = max(0, min(int(raw), 100 - taken[key]))
    taken[key] += dmg
    return dmg


def find_cheaters(deaths, hurts, in_round, n_rounds):
    """Steam IDs of players matching the anti-cheater rules."""
    kills = collections.Counter()
    hs = collections.Counter()
    died = collections.Counter()
    damage = collections.Counter()
    for df, is_kill in ((deaths, True), (hurts, False)):
        if df is None or not len(df):
            continue
        taken = collections.Counter()  # (round, victim) -> damage, capped at 100 health
        for _, row in df.iterrows():
            if not present(row.get('tick')):
                continue
            ri, _ = in_round(int(row['tick']))
            if ri is None:
                continue
            vic = str(row.get('user_steamid'))
            if is_kill:
                died[vic] += 1
            at, vt, atk = row.get('attacker_team_num'), row.get('user_team_num'), row.get('attacker_steamid')
            if not present(at, vt, atk) or at == vt:
                continue
            if is_kill:
                kills[str(atk)] += 1
                if present(row.get('headshot')) and bool(row.get('headshot')):
                    hs[str(atk)] += 1
            elif present(row.get('dmg_health')):
                damage[str(atk)] += health_damage(taken, (ri, vic), row['dmg_health'])
    return {
        p for p, k in kills.items()
        if is_cheater(k, 100 * hs[p] / k, damage[p] / n_rounds, k / max(1, died[p]))
    }


def parse_demo(path: Path, use_filter: bool = True):
    p = DemoParser(str(path))
    hdr = p.parse_header()
    map_name = hdr.get('map_name', '?')

    # Events
    ev_names = [
        'round_start', 'round_freeze_end', 'round_end', 'round_officially_ended',
        'player_death', 'player_hurt', 'weapon_fire',
        'smokegrenade_detonate', 'flashbang_detonate', 'hegrenade_detonate', 'inferno_startburn',
        'player_blind', 'bomb_planted', 'bomb_defused', 'bomb_exploded',
    ]
    evs = dict(p.parse_events(ev_names, player=['X', 'Y', 'Z', 'team_num', 'velocity_X', 'velocity_Y', 'duck_amount', 'balance', 'has_defuser', 'rank']))

    # Read actual Premier/Competitive player ranks near mid-match
    ranks = []
    ranked_ids = []
    try:
        rstarts = evs.get('round_freeze_end')
        if rstarts is not None and len(rstarts) > 2 and present(rstarts['tick'].iloc[min(4, len(rstarts) - 1)]):
            mid_tick = int(rstarts['tick'].iloc[min(4, len(rstarts) - 1)])
            df_rk = p.parse_ticks(['rank', 'team_num', 'name'], ticks=[mid_tick])
            if 'rank' in df_rk.columns:
                for _, row in df_rk.iterrows():
                    if present(row['rank']) and int(row['rank']) > 0:
                        ranks.append(int(row['rank']))
                        ranked_ids.append(str(row.get('steamid')))
    except Exception:
        pass

    rend = evs.get('round_end')
    rfreeze = evs.get('round_freeze_end')
    deaths = evs.get('player_death')
    hurts = evs.get('player_hurt')
    blinds = evs.get('player_blind')
    plants = evs.get('bomb_planted')
    defuses = evs.get('bomb_defused')

    if rend is None or len(rend) == 0 or rfreeze is None or len(rfreeze) == 0:
        return None

    # Build round windows (freeze_end -> round_end)
    fe_ticks = sorted(int(x) for x in rfreeze['tick'].dropna().tolist())
    # Deduplicate warmup / double freeze_end by matching each round_end to latest freeze_end before it
    rounds = []
    for _, row in rend.iterrows():
        if not present(row.get('tick')):
            continue
        et = int(row['tick'])
        w = row.get('winner')
        # winner can be int (2=T, 3=CT) or string ('T'/'CT')
        if str(w) in ('2', 'T', 'TERRORIST'):
            winner = 'T'
        elif str(w) in ('3', 'CT'):
            winner = 'CT'
        else:
            continue
        prev_fe = [t for t in fe_ticks if t < et]
        if not prev_fe:
            continue
        st = prev_fe[-1]
        if et - st < 64:  # ignore bogus <1s rounds
            continue
        rounds.append((st, et, winner))

    # Deduplicate rounds with same start tick
    dedup = {}
    for st, et, w in rounds:
        dedup[st] = (st, et, w)
    rounds = [dedup[k] for k in sorted(dedup)]
    n = len(rounds)
    if n == 0:
        return None

    t_wins = sum(w == 'T' for _, _, w in rounds)
    round_lens = [(et - st) / 64.0 for st, et, _ in rounds]

    def in_round(tick):
        for i, (st, et, _) in enumerate(rounds):
            if st - 320 <= tick <= et + 128:
                return i, st
        return None, None

    cheaters = find_cheaters(deaths, hurts, in_round, n) if use_filter else set()
    ranks = [r for r, sid in zip(ranks, ranked_ids) if sid not in cheaters]
    players = max(1, 10 - len(cheaters))
    scale = 10 / players  # team totals normalised to 10 players

    # Plants & defuses
    plant_rounds = set()
    plant_times = []
    if plants is not None and len(plants):
        for _, row in plants.iterrows():
            if not present(row.get('tick')):
                continue
            ri, st = in_round(int(row['tick']))
            if ri is not None:
                plant_rounds.add(ri)
                plant_times.append(max(0.0, (int(row['tick']) - st) / 64.0))
    defuse_cnt = 0
    if defuses is not None and len(defuses):
        for _, row in defuses.iterrows():
            if not present(row.get('tick')):
                continue
            ri, _ = in_round(int(row['tick']))
            if ri is not None:
                defuse_cnt += 1

    # Kills, HS%, duel dist, first kill, trades, counter-strafe, crouch
    kills_by_r = collections.defaultdict(list)
    total_kills = hs_kills = crouch_kills = counterstrafe_kills = 0
    duel_dists = []
    if deaths is not None and len(deaths):
        for _, row in deaths.iterrows():
            if not present(row.get('tick')):
                continue
            tick = int(row['tick'])
            ri, st = in_round(tick)
            if ri is None:
                continue
            at = row.get('attacker_team_num')
            vt = row.get('user_team_num')
            if not present(at, vt) or at == vt:
                continue
            kill = (
                (tick - st) / 64.0,
                str(row.get('attacker_steamid', '')), int(at),
                str(row.get('user_steamid', '')), int(vt),
            )
            # Keep every kill for trade timing; count stats only for unfiltered attackers.
            kills_by_r[ri].append(kill)
            if kill[1] in cheaters:
                continue
            total_kills += 1
            if present(row.get('headshot')) and bool(row.get('headshot')):
                hs_kills += 1
            da = row.get('attacker_duck_amount')
            if present(da) and float(da) > 0.5:
                crouch_kills += 1
            vx_v, vy_v = row.get('attacker_velocity_X'), row.get('attacker_velocity_Y')
            if present(vx_v, vy_v):
                if math.hypot(float(vx_v), float(vy_v)) < 45.0:
                    counterstrafe_kills += 1
            ax, ay, az = row.get('attacker_X'), row.get('attacker_Y'), row.get('attacker_Z')
            vx, vy, vz = row.get('user_X'), row.get('user_Y'), row.get('user_Z')
            if present(ax, ay, az, vx, vy, vz):
                duel_dists.append(math.dist((ax, ay, az), (vx, vy, vz)) / 52.5)

    first_kills = []
    trades = trade_opps = 0
    for ri, ks in kills_by_r.items():
        ks.sort(key=lambda x: x[0])
        clean = [k for k in ks if k[1] not in cheaters]
        if clean:
            first_kills.append(max(0.0, clean[0][0]))
        for i, (t1, a1, at1, v1, vt1) in enumerate(ks):
            if a1 in cheaters or v1 in cheaters:
                continue
            trade_opps += 1
            for t2, a2, at2, v2, vt2 in ks[i + 1:]:
                if t2 - t1 > 5.0:
                    break
                if v2 == a1 and at2 == vt1:
                    trades += 1
                    break

    # Damage & utility damage
    enemy_dmg = util_dmg = 0
    if hurts is not None and len(hurts):
        taken = collections.Counter()  # (round, victim) -> health already lost
        for _, row in hurts.iterrows():
            if not present(row.get('tick')):
                continue
            ri, _ = in_round(int(row['tick']))
            if ri is None:
                continue
            at = row.get('attacker_team_num')
            vt = row.get('user_team_num')
            if not present(row.get('dmg_health')):
                continue
            # Every hit (team, world, filtered players) uses up the victim's health.
            d = health_damage(taken, (ri, str(row.get('user_steamid'))), row['dmg_health'])
            if not present(at, vt) or at == vt:
                continue
            if str(row.get('attacker_steamid')) in cheaters:
                continue
            enemy_dmg += d
            if str(row.get('weapon', '')) in UTILITY_WEAPONS:
                util_dmg += d

    # Grenades by type and side
    nades = {'CT': collections.Counter(), 'T': collections.Counter()}
    for ev_key, gtype in [
        ('smokegrenade_detonate', 'smoke'),
        ('flashbang_detonate', 'flash'),
        ('hegrenade_detonate', 'he'),
        ('inferno_startburn', 'molotov'),
    ]:
        df = evs.get(ev_key)
        if df is not None and len(df):
            for _, row in df.iterrows():
                if not present(row.get('tick')) or str(row.get('user_steamid')) in cheaters:
                    continue
                ri, _ = in_round(int(row['tick']))
                if ri is None:
                    continue
                tm = row.get('user_team_num')
                if not present(tm):
                    continue
                side = 'T' if tm == 2 else ('CT' if tm == 3 else None)
                if side:
                    nades[side][gtype] += 1

    # Flash durations
    en_fl = tm_fl = 0.0
    if blinds is not None and len(blinds):
        for _, row in blinds.iterrows():
            if not present(row.get('tick')) or str(row.get('attacker_steamid')) in cheaters:
                continue
            ri, _ = in_round(int(row['tick']))
            if ri is None:
                continue
            if not present(row.get('blind_duration')):
                continue
            dur = float(row['blind_duration'])
            at = row.get('attacker_team_num')
            vt = row.get('user_team_num')
            if not present(at, vt):
                continue
            if at != vt:
                en_fl += dur
            elif str(row.get('attacker_steamid')) != str(row.get('user_steamid')):
                tm_fl += dur

    ct_n = sum(nades['CT'].values())
    t_n = sum(nades['T'].values())
    avg_rank = round(statistics.median(ranks)) if ranks else None

    return {
        'demo': path.name,
        'map': map_name,
        'median_rank': avg_rank,
        'ranks_sample': sorted(ranks)[:10],
        'rounds': n,
        'filtered_players': len(cheaters),
        't_win_pct': round(100 * t_wins / n, 1),
        'plant_pct': round(100 * len(plant_rounds) / n, 1),
        'defuse_pct': round(100 * defuse_cnt / max(1, len(plant_rounds)), 1),
        'hs_pct': round(100 * hs_kills / max(1, total_kills), 1),
        'adr': round(enemy_dmg / (n * players), 1),
        'util_dmg_per_player_rd': round(util_dmg / (n * players), 2),
        'kills_per_rd': round(scale * total_kills / n, 2),
        'trade_pct': round(100 * trades / max(1, trade_opps), 1),
        'first_kill_s_med': round(statistics.median(first_kills), 1) if first_kills else None,
        'duel_m_med': round(statistics.median(duel_dists), 1) if duel_dists else None,
        'plant_s_med': round(statistics.median(plant_times), 1) if plant_times else None,
        'round_s_med': round(statistics.median(round_lens), 1) if round_lens else None,
        'nades_per_rd': round(scale * (ct_n + t_n) / n, 2),
        'ct_nades_per_rd': round(scale * ct_n / n, 2),
        't_nades_per_rd': round(scale * t_n / n, 2),
        'en_flash_s_rd': round(scale * en_fl / n, 2),
        'tm_flash_s_rd': round(scale * tm_fl / n, 2),
        'crouch_kill_pct': round(100 * crouch_kills / max(1, total_kills), 1),
        'counterstrafe_kill_pct': round(100 * counterstrafe_kills / max(1, total_kills), 1),
    }


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('target', help='path to .dem file, directory, or glob')
    ap.add_argument('--json', action='store_true', help='print JSON instead of a Markdown table')
    ap.add_argument('--no-filter', action='store_true', help='disable the anti-cheater filter')
    a = ap.parse_args()
    p = Path(a.target)
    if p.is_dir():
        files = sorted(p.glob('*.dem'))
    elif p.is_file():
        files = [p]
    else:
        files = sorted(Path(x) for x in glob.glob(a.target))
    rows = []
    failed = 0
    for f in files:
        try:
            if r := parse_demo(f, use_filter=not a.no_filter):
                rows.append(r)
        except (KeyboardInterrupt, SystemExit):
            raise
        except BaseException as e:  # demoparser2 can raise a Rust PanicException
            failed += 1
            print(f'WARNING: skipped {f.name}: {type(e).__name__}: {e}', file=sys.stderr)
    if not rows:
        sys.exit(f'No usable demo ({len(files)} found, {failed} failed).')
    if not a.no_filter:
        print(f"Anti-cheater filter: excluded {sum(r['filtered_players'] for r in rows)} player(s) "
              f"in {len(rows)} demo(s).", file=sys.stderr)
    if a.json:
        print(json.dumps(rows, indent=2))
        return
    print('| Demo | Map | Rank | Rd | T% | Plant% | HS% | ADR | UtilDmg | Trade% | Nades/Rd (CT/T) | EnFl/TmFl | 1stKill | Duell m | Crouch% |')
    print('|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|')
    for r in rows:
        print(f"| {r['demo'][:22]} | {r['map']} | {r['median_rank']} | {r['rounds']} | {r['t_win_pct']} | {r['plant_pct']} | {r['hs_pct']} | {r['adr']} | {r['util_dmg_per_player_rd']} | {r['trade_pct']} | {r['nades_per_rd']} ({r['ct_nades_per_rd']}/{r['t_nades_per_rd']}) | {r['en_flash_s_rd']}/{r['tm_flash_s_rd']} | {r['first_kill_s_med']}s | {r['duel_m_med']} | {r['crouch_kill_pct']} |")


if __name__ == '__main__':
    main()

