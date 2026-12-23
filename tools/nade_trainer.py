"""Match-driven grenade lineup trainer for NadeSystem.

Reads finished server.log runs for a map, matches every `threw <type> [x y z]` to its closest lineup in
NadeSystem/grenades/<map>_<type>.json, scores each lineup by round outcomes (round win lift, plant lift,
enemy flash seconds vs. 2x team flash seconds, HE/molotov damage, thrower survival +5s), and produces
pruned + rank-tiered Generation-N lineup files.

Usage:
  python tools/nade_trainer.py eval <map> [--runs-dir DIR] [--grenades-dir DIR] [--glob "*"]
  python tools/nade_trainer.py evolve <map> --gen 2 [--out-dir out_nades]

Exits with code 1 (and writes nothing) if no run rounds or no grenade throws are found.
"""
import argparse
import collections
import glob
import json
import math
import re
import sys
from pathlib import Path

BOTRUN = Path('.')
GRENADE_DIR = Path('grenades')

TS_RE = re.compile(r'^L \d+/\d+/\d+ - (\d+):(\d+):(\d+): (.*)$')
THREW_RE = re.compile(r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" threw (\w+) \[(-?\d+) (-?\d+) (-?\d+)\]')
KILL_RE = re.compile(r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[(-?\d+) (-?\d+) (-?\d+)\] killed "([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[(-?\d+) (-?\d+) (-?\d+)\] with "([^"]+)"')
ATK_RE = re.compile(r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[.*?\] attacked "([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[.*?\] with "([^"]+)" \(damage "(\d+)"\)')
BLIND_RE = re.compile(r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" blinded for ([0-9.]+) by "([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" from flashbang')

LOG_TO_JSON_TYPE = {
    'smokegrenade': 'smoke',
    'flashbang': 'flash',
    'hegrenade': 'he',
    'molotov': 'molotov',
    'incgrenade': 'molotov',
}


def load_lineups(map_name: str):
    if not GRENADE_DIR.is_dir():
        sys.exit(f'Grenade folder not found: {GRENADE_DIR} (use --grenades-dir)')
    by_type = {}
    for t in ('smoke', 'flash', 'he', 'molotov'):
        f = GRENADE_DIR / f'{map_name}_{t}.json'
        try:
            data = json.loads(f.read_text(encoding='utf-8')) if f.exists() else []
        except (OSError, ValueError) as e:
            sys.exit(f'Cannot read {f}: {e}')
        if not isinstance(data, list):
            sys.exit(f'{f}: expected a JSON list of lineups')
        by_type[t] = [lu for lu in data if isinstance(lu, dict)]
    if not any(by_type.values()):
        sys.exit(f'No lineups for map "{map_name}" in {GRENADE_DIR}')
    return by_type


def match_lineup(lineups, pos, max_dist=110.0):
    best, bd = None, max_dist
    px, py, pz = pos
    for lu in lineups:
        lp = lu.get('projectilePosition')
        if not isinstance(lp, dict) or not all(k in lp for k in ('x', 'y', 'z')):
            continue
        d = math.dist((px, py, pz), (lp['x'], lp['y'], lp['z']))
        if d < bd:
            best, bd = lu, d
    return best, bd


def evaluate(map_name: str, pattern: str):
    lineups = load_lineups(map_name)
    stats = {}
    key_of = {}  # id(lineup object) -> (grenade_type, lineup_id); ids are only unique per type
    for t, lst in lineups.items():
        for index, lu in enumerate(lst):
            lineup_id = lu.get('id', f'index-{index}')
            key = (t, str(lineup_id))
            if key in stats:
                key = (t, f'{lineup_id}#{index}')
            key_of[id(lu)] = key
            stats[key] = {
                'id': lineup_id, 'type': t, 'desc': lu.get('description', ''),
                'uses': 0, 'wins': 0, 'plants': 0, 't_uses': 0, 'ct_uses': 0,
                'died_fast': 0, 'enemy_flash_s': 0.0, 'team_flash_s': 0.0,
                'util_dmg': 0, 'lu': lu,
            }

    dirs = sorted(Path(p) for p in glob.glob(str(BOTRUN / pattern)) if Path(p).is_dir())
    total_rounds = 0
    baseline_wins = {'T': 0, 'CT': 0}
    baseline_plants = 0
    matched_throws = 0
    unmatched_throws = 0

    for d in dirs:
        rj = d / 'run.json'
        log = d / 'server.log'
        if not log.exists():
            continue
        try:
            meta = json.loads(rj.read_text(encoding='utf-8')) if rj.exists() else {}
        except (OSError, ValueError) as e:
            print(f'WARNING: skipped {d.name}: bad run.json ({e})', file=sys.stderr)
            continue
        if meta.get('map') and meta['map'] != map_name:
            continue
        if meta.get('vanilla'):
            continue
        ts = float(meta.get('timescale') or meta.get('speed') or 1.0)

        lines = log.read_text(encoding='utf-8', errors='replace').splitlines()
        ms = 0
        for i, l in enumerate(lines):
            if '"Match_Start"' in l:
                ms = i
        lines = lines[ms:]

        rounds, cur = [], None
        day_off, prev_s = 0, None
        for l in lines:
            m = TS_RE.match(l)
            if not m:
                continue
            s = int(m[1]) * 3600 + int(m[2]) * 60 + int(m[3]) + day_off
            if prev_s is not None and s < prev_s - 3600:
                day_off += 86400
                s += 86400
            prev_s = s
            b = m[4]
            if 'World triggered "Round_Start"' in b:
                cur = {'start': s, 'winner': None, 'planted': False, 'throws': [], 'deaths': [], 'blinds': [], 'udmg': []}
            elif cur is not None:
                if 'World triggered "Round_End"' in b:
                    rounds.append(cur)
                    cur = None
                elif 'SFUI_Notice_Terrorists_Win' in b or 'SFUI_Notice_Target_Bombed' in b:
                    cur['winner'] = 'T'
                elif 'SFUI_Notice_CTs_Win' in b or 'SFUI_Notice_Bomb_Defused' in b or 'SFUI_Notice_Target_Saved' in b:
                    cur['winner'] = 'CT'
                elif 'Planted_The_Bomb' in b:
                    cur['planted'] = True
                elif tm := THREW_RE.match(b):
                    cur['throws'].append(((s - cur['start']) * ts, tm[1], 'T' if tm[3] == 'TERRORIST' else 'CT', tm[4], (int(tm[5]), int(tm[6]), int(tm[7]))))
                elif km := KILL_RE.match(b):
                    cur['deaths'].append(((s - cur['start']) * ts, km[7]))
                elif bm := BLIND_RE.match(b):
                    cur['blinds'].append(((s - cur['start']) * ts, bm[5], bm[7] != bm[3], bm[1] == bm[5], float(bm[4])))
                elif am := ATK_RE.match(b):
                    if am[7] in ('hegrenade', 'inferno', 'molotov', 'incgrenade') and am[3] != am[6]:
                        cur['udmg'].append(((s - cur['start']) * ts, am[1], am[7], int(am[8])))

        for r in rounds[3:]:
            if not r['winner']:
                continue
            total_rounds += 1
            baseline_wins[r['winner']] += 1
            if r['planted']:
                baseline_plants += 1
            for t_s, who, side, gtype, pos in r['throws']:
                jt = LOG_TO_JSON_TYPE.get(gtype)
                if not jt:
                    continue
                lu, _ = match_lineup(lineups[jt], pos)
                if not lu:
                    unmatched_throws += 1
                    continue
                matched_throws += 1
                st = stats[key_of[id(lu)]]
                st['uses'] += 1
                if side == 'T':
                    st['t_uses'] += 1
                else:
                    st['ct_uses'] += 1
                if r['winner'] == side:
                    st['wins'] += 1
                if side == 'T' and r['planted']:
                    st['plants'] += 1
                if any(dt >= t_s and dt - t_s <= 5.0 and vic == who for dt, vic in r['deaths']):
                    st['died_fast'] += 1
                if jt == 'flash':
                    for bt, atk, is_enemy, is_self, dur in r['blinds']:
                        if atk == who and 0 <= bt - t_s <= 4.0 and not is_self:
                            if is_enemy:
                                st['enemy_flash_s'] += dur
                            else:
                                st['team_flash_s'] += dur
                elif jt in ('he', 'molotov'):
                    for ut, atk, wep, dmg in r['udmg']:
                        if atk == who and 0 <= ut - t_s <= 9.0:
                            st['util_dmg'] += dmg

    t_base = baseline_wins['T'] / max(1, total_rounds)
    ct_base = baseline_wins['CT'] / max(1, total_rounds)
    ranked = []
    for st in stats.values():
        u = st['uses']
        if u == 0:
            score = 0.0
            win_lift = 0.0
        else:
            exp_wr = (st['t_uses'] * t_base + st['ct_uses'] * ct_base) / u
            win_lift = (st['wins'] / u) - exp_wr
            fast_death = st['died_fast'] / u
            flash_net = (st['enemy_flash_s'] - 2.0 * st['team_flash_s']) / u
            dmg_per = st['util_dmg'] / u
            # Combined impact score (empirical Bayes damped by u / (u + 4))
            shrink = u / (u + 4.0)
            score = shrink * (2.5 * win_lift - 0.6 * fast_death + 0.12 * flash_net + 0.015 * dmg_per)
        st['score'] = round(score, 3)
        st['win_lift'] = round(win_lift * 100, 1)
        ranked.append(st)
    ranked.sort(key=lambda x: (-x['score'], -x['uses']))
    return {
        'map': map_name, 'rounds': total_rounds, 't_base_pct': round(100 * t_base, 1),
        'plant_base_pct': round(100 * baseline_plants / max(1, total_rounds), 1),
        'matched_throws': matched_throws, 'unmatched_throws': unmatched_throws,
        'lineups_total': len(ranked), 'lineups_used': sum(x['uses'] > 0 for x in ranked),
        'ranked': ranked,
    }


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('cmd', choices=('eval', 'evolve'), help='eval: report only; evolve: also write pruned lineups')
    ap.add_argument('map', help='map name, e.g. de_dust2')
    ap.add_argument('--glob', default='*', help='run folder glob inside --runs-dir (default: *)')
    ap.add_argument('--gen', type=int, default=2, help='generation number of the output folder (default: 2)')
    ap.add_argument('--runs-dir', default='.', help='directory containing bot run folders (default: .)')
    ap.add_argument('--grenades-dir', default='grenades', help='folder with <map>_<type>.json lineups')
    ap.add_argument('--out-dir', default='out_nades', help='output folder for evolve (default: out_nades)')
    a = ap.parse_args()

    global BOTRUN, GRENADE_DIR; BOTRUN = Path(a.runs_dir); GRENADE_DIR = Path(a.grenades_dir)
    res = evaluate(a.map, a.glob)
    if not res['rounds']:
        sys.exit(f'No runs with scored rounds for "{a.map}" matching "{a.glob}" in {BOTRUN}')
    if not res['matched_throws'] + res['unmatched_throws']:
        sys.exit(f'No grenade events found in {res["rounds"]} rounds for "{a.map}"')
    print(f"Map: {res['map']} | Rounds: {res['rounds']} (T {res['t_base_pct']}%, Plant {res['plant_base_pct']}%) | "
          f"Matched throws: {res['matched_throws']} (unmatched {res['unmatched_throws']}) | "
          f"Used lineups: {res['lineups_used']}/{res['lineups_total']}")
    used = [x for x in res['ranked'] if x['uses'] >= 2]
    print('\nTop 10 Lineups:')
    for x in used[:10]:
        print(f"  {x['type']:7s} score={x['score']:+.3f} uses={x['uses']:3d} winLift={x['win_lift']:+5.1f}% "
              f"enFl={x['enemy_flash_s']:.1f}s tmFl={x['team_flash_s']:.1f}s dmg={x['util_dmg']:3d} | {x['desc']}")
    print('\nBottom 10 Lineups (prune candidates):')
    for x in used[-10:]:
        print(f"  {x['type']:7s} score={x['score']:+.3f} uses={x['uses']:3d} winLift={x['win_lift']:+5.1f}% "
              f"enFl={x['enemy_flash_s']:.1f}s tmFl={x['team_flash_s']:.1f}s dmg={x['util_dmg']:3d} | {x['desc']}")

    if a.cmd == 'evolve':
        out = Path(a.out_dir) / a.map / f'gen_{a.gen}'
        out.mkdir(parents=True, exist_ok=True)
        # Keep lineups that are not strongly negative (score > -0.15 or under-explored uses < 4)
        kept_by_type = collections.defaultdict(list)
        pruned = []
        for x in res['ranked']:
            if x['uses'] >= 4 and x['score'] <= -0.15:
                pruned.append(x['desc'])
            else:
                kept_by_type[x['type']].append(x['lu'])
        for t in ('smoke', 'flash', 'he', 'molotov'):
            (out / f'{a.map}_{t}.json').write_text(json.dumps(kept_by_type[t], indent=2), encoding='utf-8')
        # Also create rank-tiered subsets (p5k gets only top 15% simple smokes, p15k top 55%, p25k 100%)
        for rk, keep_frac, types in [
            ('p5k', 0.15, ('smoke',)),
            ('p10k', 0.35, ('smoke', 'flash')),
            ('p15k', 0.60, ('smoke', 'flash', 'molotov')),
            ('p20k', 0.85, ('smoke', 'flash', 'molotov', 'he')),
            ('p25k', 1.00, ('smoke', 'flash', 'molotov', 'he')),
        ]:
            rdir = out / rk
            rdir.mkdir(exist_ok=True)
            for t in ('smoke', 'flash', 'he', 'molotov'):
                src = kept_by_type[t] if t in types else []
                n_keep = max(1, int(len(src) * keep_frac)) if src else 0
                (rdir / f'{a.map}_{t}.json').write_text(json.dumps(src[:n_keep], indent=2), encoding='utf-8')
        (out / 'report.json').write_text(json.dumps({
            'map': res['map'], 'rounds': res['rounds'], 'pruned_count': len(pruned), 'pruned': pruned,
            'top10': [{k: v for k, v in x.items() if k != 'lu'} for x in used[:10]],
            'bottom10': [{k: v for k, v in x.items() if k != 'lu'} for x in used[-10:]],
        }, indent=2), encoding='utf-8')
        print(f'\nSaved Gen-{a.gen} (+ rank tiers p5k..p25k) to {out}, pruned {len(pruned)} harmful lineups')


if __name__ == '__main__':
    main()

