"""Extended human-comparable CS2 bot metrics from server.log (HS %, ADR, utility dmg, flash efficiency, trades, buys).

Usage:
  python tools/metrics_ext.py <run_name_or_glob> [--dir RUNS_DIR] [--ts N] [--skip 3] [--per-bot] [--json]
  python tools/metrics_ext.py "v8b_*"

Damage (ADR, utility, team) counts health actually removed: every player starts a round at 100 HP and
overkill is cut off. --per-bot adds kills, deaths, ADR and HS% per bot; rank, role and personality come
from the "[HumanBots] Assigned ..." lines in the run's console.log (last assignment wins).

Exits with code 1 if no matching run has a scored round.

Timescale: --ts if given, else "timescale" (or "speed") from the run's run.json, else 1.0.
"""
import argparse
import collections
import glob
import json
import math
import re
import statistics
import sys
from pathlib import Path

BOTRUN = Path('.')

TS_RE = re.compile(r'^L \d+/\d+/\d+ - (\d+):(\d+):(\d+): (.*)$')
KILL_RE = re.compile(
    r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[(-?\d+) (-?\d+) (-?\d+)\] '
    r'killed "([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[(-?\d+) (-?\d+) (-?\d+)\] '
    r'with "([^"]+)"(.*)'
)
ATK_RE = re.compile(
    r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[(-?\d+) (-?\d+) (-?\d+)\] '
    r'attacked "([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" \[(-?\d+) (-?\d+) (-?\d+)\] '
    r'with "([^"]+)" \(damage "(\d+)"\) \(damage_armor "(\d+)"\) \(health "(\d+)"\) \(armor "(\d+)"\) \(hitgroup "([^"]+)"\)'
)
THREW_RE = re.compile(
    r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" threw (\w+) \[(-?\d+) (-?\d+) (-?\d+)\]'
)
BLIND_RE = re.compile(
    r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" blinded for ([0-9.]+) by '
    r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" from flashbang'
)
PLANT_RE = re.compile(r'triggered "Planted_The_Bomb" at bombsite ([AB])')
BUY_RE = re.compile(r'"([^"<]+)<(\d+)><[^>]*><(CT|TERRORIST)>" purchased "([^"]+)"')

ASSIGNED_RE = re.compile(
    r'\[HumanBots\] Assigned \S+ slot=\d+ \((.+?)\) -> rank=(\S+) role=(\S+) char=(\S+)'
)

UTILITY_WEAPONS = {'hegrenade', 'inferno', 'molotov', 'incgrenade', 'flashbang', 'smokegrenade'}


def to_sec(h, m, s):
    return int(h) * 3600 + int(m) * 60 + int(s)


def load_assignments(run_dir: Path):
    """Bot name -> rank/role/personality from console.log."""
    log = run_dir / 'console.log'
    if not log.exists():
        print(f'WARNING: {run_dir.name}: no console.log, rank/role/personality unknown', file=sys.stderr)
        return {}
    text = log.read_text(encoding='utf-8', errors='replace')
    return {m[1]: {'rank': m[2], 'role': m[3], 'personality': m[4]} for m in ASSIGNED_RE.finditer(text)}


def per_bot_stats(run_dir: Path, rounds):
    names = load_assignments(run_dir)
    stats = collections.defaultdict(collections.Counter)
    for name in names:
        stats[name]  # list assigned bots even without a single event
    for r in rounds:
        for k in r['kills']:
            stats[k['vic']]['deaths'] += 1
            if k['atk_team'] != k['vic_team']:
                stats[k['atk']]['kills'] += 1
                stats[k['atk']]['hs'] += k['hs']
        for a in r['attacks']:
            if a['atk_team'] != a['vic_team']:
                stats[a['atk']]['dmg'] += a['dmg']
    bots = [{
        'bot': name,
        **names.get(name, {'rank': None, 'role': None, 'personality': None}),
        'kills': c['kills'],
        'deaths': c['deaths'],
        'adr': round(c['dmg'] / len(rounds), 1),
        'hs_pct': round(100 * c['hs'] / max(1, c['kills']), 1),
    } for name, c in stats.items()]
    return sorted(bots, key=lambda b: (-b['kills'], b['bot']))


def analyze_log(run_dir: Path, ts: float | None = None, skip: int = 3, per_bot: bool = False):
    log_path = run_dir / 'server.log'
    if not log_path.exists():
        return None
    rj = run_dir / 'run.json'
    meta = {}
    if rj.exists():
        try:
            meta = json.loads(rj.read_text(encoding='utf-8'))
        except (OSError, ValueError) as e:  # ValueError covers JSONDecodeError and bad encoding
            print(f'WARNING: {run_dir.name}: cannot read run.json ({e}), using defaults', file=sys.stderr)
        if not isinstance(meta, dict):
            print(f'WARNING: {run_dir.name}: run.json is not an object, using defaults', file=sys.stderr)
            meta = {}
    if ts is None:
        ts = float(meta.get('timescale') or meta.get('speed') or 1.0)

    lines = log_path.read_text(encoding='utf-8', errors='replace').splitlines()
    # Keep only lines after the last Match_Start
    ms_idx = 0
    for i, line in enumerate(lines):
        if '"Match_Start"' in line:
            ms_idx = i
    lines = lines[ms_idx:]

    rounds = []
    cur = None
    day_offset = 0
    prev_sec = None

    for line in lines:
        m = TS_RE.match(line)
        if not m:
            continue
        sec = to_sec(m[1], m[2], m[3]) + day_offset
        if prev_sec is not None and sec < prev_sec - 3600:
            day_offset += 86400
            sec += 86400
        prev_sec = sec
        body = m[4]

        if 'World triggered "Round_Start"' in body:
            cur = {
                'start': sec, 'end': None, 'winner': None, 'reason': None,
                'plant': None, 'plant_t': None, 'defused': False,
                'kills': [], 'attacks': [], 'throws': [], 'blinds': [], 'buys': [],
                'hp': {},  # victim id -> health left
            }
            continue
        if cur is None:
            continue
        if 'World triggered "Round_End"' in body:
            cur['end'] = sec
            rounds.append(cur)
            cur = None
            continue
        if 'SFUI_Notice_Terrorists_Win' in body or 'SFUI_Notice_Target_Bombed' in body:
            cur['winner'] = 'T'
            cur['reason'] = 'bomb' if 'Target_Bombed' in body else 'elim'
        elif 'SFUI_Notice_CTs_Win' in body or 'SFUI_Notice_Bomb_Defused' in body or 'SFUI_Notice_Target_Saved' in body:
            cur['winner'] = 'CT'
            cur['reason'] = 'defuse' if 'Defused' in body else ('time' if 'Saved' in body else 'elim')
            if 'Defused' in body:
                cur['defused'] = True
        elif pm := PLANT_RE.search(body):
            cur['plant'] = pm[1]
            cur['plant_t'] = (sec - cur['start']) * ts
        elif km := KILL_RE.match(body):
            atk_p = (int(km[4]), int(km[5]), int(km[6]))
            vic_p = (int(km[10]), int(km[11]), int(km[12]))
            dist_m = math.dist(atk_p, vic_p) / 52.5
            cur['kills'].append({
                't': (sec - cur['start']) * ts,
                'atk': km[1], 'atk_team': km[3], 'atk_pos': atk_p,
                'vic': km[7], 'vic_team': km[9], 'vic_pos': vic_p,
                'weapon': km[13], 'hs': '(headshot' in km[14],
                'dist_m': dist_m,
            })
        elif am := ATK_RE.match(body):
            # The logged damage includes overkill; only count health the victim still had.
            dmg = min(int(am[14]), cur['hp'].get(am[8], 100))
            cur['hp'][am[8]] = int(am[16])
            cur['attacks'].append({
                't': (sec - cur['start']) * ts,
                'atk': am[1], 'atk_team': am[3],
                'vic': am[7], 'vic_team': am[9],
                'weapon': am[13], 'dmg': dmg, 'hitgroup': am[18],
            })
        elif tm := THREW_RE.match(body):
            cur['throws'].append({
                't': (sec - cur['start']) * ts,
                'who': tm[1], 'team': tm[3], 'type': tm[4],
                'pos': (int(tm[5]), int(tm[6]), int(tm[7])),
            })
        elif bm := BLIND_RE.match(body):
            cur['blinds'].append({
                't': (sec - cur['start']) * ts,
                'vic': bm[1], 'vic_team': bm[3], 'dur': float(bm[4]),
                'atk': bm[5], 'atk_team': bm[7],
            })
        elif buym := BUY_RE.match(body):
            cur['buys'].append({'who': buym[1], 'team': buym[3], 'item': buym[4]})

    valid = [r for r in rounds[skip:] if r['winner']]
    n = len(valid)
    if n == 0:
        return None

    t_wins = sum(r['winner'] == 'T' for r in valid)
    plants_a = sum(r['plant'] == 'A' for r in valid)
    plants_b = sum(r['plant'] == 'B' for r in valid)
    defuses = sum(r['defused'] for r in valid)

    total_kills = 0
    hs_kills = 0
    enemy_dmg = 0
    util_dmg = 0
    team_dmg = 0
    trades = 0
    trade_opps = 0
    enemy_flash_s = 0.0
    team_flash_s = 0.0
    enemy_flash_cnt = 0
    team_flash_cnt = 0
    nades_by_type = collections.Counter()
    weapons = collections.Counter()
    first_kills_s = []
    duel_dists = []
    plant_times = []
    round_lens = []
    awp_buys = 0
    rifle_buys = 0
    smg_buys = 0

    for r in valid:
        if r['end'] is not None:
            round_lens.append((r['end'] - r['start']) * ts)
        if r['plant_t'] is not None:
            plant_times.append(r['plant_t'])
        ks = r['kills']
        if ks:
            first_kills_s.append(ks[0]['t'])
        for i, k in enumerate(ks):
            if k['atk_team'] == k['vic_team']:
                continue
            total_kills += 1
            if k['hs']:
                hs_kills += 1
            duel_dists.append(k['dist_m'])
            weapons[k['weapon']] += 1
            # Trade check: did the killer die within 5 game seconds to a teammate of victim?
            trade_opps += 1
            for k2 in ks[i + 1:]:
                if k2['t'] - k['t'] > 5.0:
                    break
                if k2['vic'] == k['atk'] and k2['atk_team'] == k['vic_team']:
                    trades += 1
                    break
        for a in r['attacks']:
            if a['atk_team'] == a['vic_team']:
                team_dmg += a['dmg']
            else:
                enemy_dmg += a['dmg']
                if a['weapon'] in UTILITY_WEAPONS:
                    util_dmg += a['dmg']
        for th in r['throws']:
            nades_by_type[th['type']] += 1
        for bl in r['blinds']:
            if bl['atk_team'] == bl['vic_team']:
                if bl['atk'] != bl['vic']:
                    team_flash_s += bl['dur']
                    team_flash_cnt += 1
            else:
                enemy_flash_s += bl['dur']
                enemy_flash_cnt += 1
        for b in r['buys']:
            it = b['item']
            if it == 'awp':
                awp_buys += 1
            elif it in ('ak47', 'm4a1', 'm4a1_silencer', 'galilar', 'famas', 'aug', 'sg556'):
                rifle_buys += 1
            elif it in ('mp9', 'mac10', 'mp7', 'ump45', 'p90', 'mp5sd', 'bizon'):
                smg_buys += 1

    result = {
        'run': run_dir.name,
        'map': meta.get('map', run_dir.name),
        'rank': meta.get('rank'),
        'skill': meta.get('skill', 'valve' if meta.get('vanilla') else '?'),
        'vanilla': bool(meta.get('vanilla')),
        'rounds': n,
        't_win_pct': round(100 * t_wins / n, 1),
        'plant_pct': round(100 * (plants_a + plants_b) / n, 1),
        'plants_a': plants_a,
        'plants_b': plants_b,
        'defuse_pct': round(100 * defuses / max(1, plants_a + plants_b), 1),
        'hs_pct': round(100 * hs_kills / max(1, total_kills), 1),
        'adr': round(enemy_dmg / (n * 10), 1),
        'util_dmg_per_player_rd': round(util_dmg / (n * 10), 2),
        'team_dmg_per_rd': round(team_dmg / n, 1),
        'kills_per_rd': round(total_kills / n, 2),
        'trade_pct': round(100 * trades / max(1, trade_opps), 1),
        'first_kill_s_med': round(statistics.median(first_kills_s), 1) if first_kills_s else None,
        'duel_m_med': round(statistics.median(duel_dists), 1) if duel_dists else None,
        'plant_s_med': round(statistics.median(plant_times), 1) if plant_times else None,
        'round_s_med': round(statistics.median(round_lens), 1) if round_lens else None,
        'nades_per_rd': round(sum(nades_by_type.values()) / n, 2),
        'nades_breakdown': dict(nades_by_type),
        'enemy_flash_s_per_rd': round(enemy_flash_s / n, 2),
        'team_flash_s_per_rd': round(team_flash_s / n, 2),
        'flash_ratio': round(enemy_flash_s / max(0.01, team_flash_s), 2) if (enemy_flash_s or team_flash_s) else None,
        'buys_per_rd': {'rifle': round(rifle_buys / n, 2), 'smg': round(smg_buys / n, 2), 'awp': round(awp_buys / n, 2)},
    }
    if per_bot:
        result['bots'] = per_bot_stats(run_dir, valid)
    return result


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('pattern', help='run folder name or glob inside --dir')
    ap.add_argument('--ts', type=float, default=None, help='timescale (default: run.json, else 1.0)')
    ap.add_argument('--skip', type=int, default=3, help='rounds to skip after the last Match_Start (default: 3)')
    ap.add_argument('--dir', default='.', help='directory containing bot run folders')
    ap.add_argument('--json', action='store_true', help='print JSON instead of Markdown tables')
    ap.add_argument('--per-bot', action='store_true', help='add per-bot kills, deaths, ADR, HS%%, rank, role, personality')
    a = ap.parse_args()

    dirs = sorted(Path(p) for p in glob.glob(str(Path(a.dir) / a.pattern)) if Path(p).is_dir())
    rows = [r for d in dirs if (r := analyze_log(d, a.ts, a.skip, a.per_bot))]
    if not rows:
        print(f'ERROR: no scored rounds in {len(dirs)} run folder(s) matching "{a.pattern}" in "{a.dir}"',
              file=sys.stderr)
        sys.exit(1)
    if a.json:
        print(json.dumps(rows, indent=2))
        return
    print(f"| Run | Map | Rd | T% | Plant% | HS% | ADR | UtilDmg | Trade% | Nades/Rd | EnFlash/Rd | TmFlash/Rd | 1stKill s | Duell m |")
    print(f"|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
    for r in rows:
        print(f"| {r['run']} | {r['map']} | {r['rounds']} | {r['t_win_pct']} | {r['plant_pct']} | {r['hs_pct']} | {r['adr']} | {r['util_dmg_per_player_rd']} | {r['trade_pct']} | {r['nades_per_rd']} | {r['enemy_flash_s_per_rd']} | {r['team_flash_s_per_rd']} | {r['first_kill_s_med']} | {r['duel_m_med']} |")
    if a.per_bot:
        print('\n| Run | Bot | Rank | Role | Personality | Kills | Deaths | ADR | HS% |')
        print('|---|---|---|---|---|---:|---:|---:|---:|')
        for r in rows:
            for b in r['bots']:
                print(f"| {r['run']} | {b['bot']} | {b['rank'] or '?'} | {b['role'] or '?'} | {b['personality'] or '?'} "
                      f"| {b['kills']} | {b['deaths']} | {b['adr']} | {b['hs_pct']} |")


if __name__ == '__main__':
    main()

