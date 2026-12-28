"""Records the lines of the bots once with a cloud voice (Gemini TTS), so that the game only plays files.

python tools/voicebank.py templates <work>                 the typed lines, for the spoken version (spoken.tsv: template id, mood, text)
python tools/voicebank.py plan <work>                      lines.json: key, mood, spoken text, most needed first
python tools/voicebank.py record <work> --key <file>       one request = 100 lines of two voices that take turns; continues where it stopped
python tools/voicebank.py cut <work>                       finds every line in the recording, checks the words, writes <work>/clips/<voice>/*.wav
Then: dotnet run --project tests/SpeechTests -c Release -- pack <work>/clips <plugin>/voicebank

The key file is only read, never printed or copied. Lines with {place} are replaced by a fixed set of calls per place (VoiceBank.cs, PlaceCall).
"""
import argparse, base64, difflib, glob, json, os, random, re, subprocess, sys, time, urllib.error, urllib.request
from pathlib import Path

SRC = Path(__file__).resolve().parents[1] / 'src/HumanBots'
MODEL = 'gemini-3.8-flash-tts'
URL = 'https://generativelanguage.googleapis.com/v1beta/interactions'
VOICES = ['Achird', 'Schedar', 'Orus', 'Iapetus', 'Callirrhoe', 'Algieba', 'Zubenelgenubi', 'Umbriel']
PER_REQUEST = 100
BASE = 'ordinary person on a phone call with a friend, unprepared, plain, '
MOODS = {'calm': 'flat, matter of fact', 'focused': 'concentrating, quick', 'urgent': 'alert, hurried, a little louder', 'hyped': 'happy, upbeat', 'annoyed': 'a bit annoyed, dry',
         'amused': 'amused, smiling', 'quiet': 'low voice, almost whispering'}
# The same order as in VoiceBank.PlaceCall.
CALLS = {'one': [('urgent', 'One, {p}.'), ('focused', "There's one {p}.")], 'two': [('urgent', 'Two {p}, two.')], 'many': [('urgent', "They're all {p}, there's a bunch of them.")],
         'lit': [('urgent', "He's one shot, {p}."), ('focused', "He's really low, {p}.")], 'dead': [('annoyed', "I'm dead. He's {p}."), ('calm', 'Got me from {p}.')],
         'awp': [('annoyed', "Awp, {p}. Be careful.")], 'killed': [('focused', 'Got one, {p}.')], 'seen': [('focused', "He's {p}.")]}
# Easter egg: a stage actor (Gemini, recorded with the others) and an anime hero (made elsewhere, <work>/clips/egg_anime). Only jokes and small talk, never a call that matters.
EGG = ('plan.fun', 'social.', 'praise.', 'drama.', 'tilt.')
EGG_LINES = 300
EGG_STYLE = 'theatrical stage actor, overly dramatic, grand gestures, '
EGG_MOODS = {'amused': 'laughing villain', 'hyped': 'triumphant, shouting with joy', 'annoyed': 'tragic, deeply betrayed'}
# Only voice callouts a human would actually make on mic; everything else stays in text chat.
SPOKEN_SITUATIONS = (
    'plan.', 'eco.hero_buy', 'eco.drop_', 'eco.awp_buy', 'eco.saving', 'mid.', 'info.',
    'micro.stick_defuse', 'micro.smoke_fade', 'micro.wait_smoke', 'micro.wide_swing',
    'micro.blinded', 'micro.fake_defuse', 'micro.fake_plant',
    'bomb.', 'clutch.enter', 'clutch.won', 'clutch.lost', 'praise.',
    'social.sorry', 'social.greet', 'social.support', 'social.halftime',
    'round.won', 'round.lost', 'round.comeback_hope', 'tilt.whiff',
    'strat.no_trade', 'strat.solo_push', 'drama.',
)
FIRST = ['info.', 'bomb.', 'micro.', 'mid.', 'clutch.', 'plan.ack', 'plan.', 'eco.', 'praise.', 'round.', 'strat.', 'drama.', 'social.', 'tilt.']   # most needed first


def rows():
    out = []
    def walk(o, c):
        if isinstance(o, dict):
            c = {**c, **{k: o[k] for k in ('situation',) if k in o}}
            for k, v in o.items():
                if k == 'text':
                    out.extend((t, c.get('situation', '')) for t in (v if isinstance(v, list) else [v]))
                else:
                    walk(v, c)
        elif isinstance(o, list):
            for x in o:
                walk(x, c)
    for f in sorted((SRC / 'dialogue').glob('*.en.json')):
        walk(json.loads(f.read_text(encoding='utf-8')), {})
    return [r for r in out if not r[1].startswith('all.')]          # all chat is never spoken


def places():
    t = json.loads(re.sub(r'^\s*//.*$', '', (SRC / 'places.json').read_text(encoding='utf-8'), flags=re.M))
    extra = ['A site', 'B site', 'CT spawn', 'T spawn', 'top mid', 'mid', 'catwalk', 'apartments', 'upper tunnel', 'lower tunnel', 'sniper nest',
             # areas of the airport map
             'A halls', 'A main', 'A short', 'A upper', 'B bridge', 'B doors', 'B halls', 'B main', 'B platform', 'B ramp', 'B short', 'back door', 'back of A', 'back of B', 'bags', 'balcony',
             'banana', 'CT lane', 'connector', 'crossing', 'cubby', 'ducts', 'entrance', 'food prep', 'foyer', 'front hall', 'garage', 'gate', 'loading dock', 'lobby', 'lockers', 'loft', 'A long',
             'long doors', 'lower mid', 'main lobby', 'mid bridge', 'mid doors', 'observation', 'outside long', 'rafters', 'second mid', 'side hall', 'side room', 'split', 'stair', 'stairs', 'roof',
             'sun room', 'T main', 'T mid', 'T stairs', 'T upper', 'tunnel', 'upper catwalk', 'vents', 'walkway']
    return sorted({p for m in t.values() for p in m.values()} | set(extra))


def said_place(p):
    p = re.sub(r'^([AB]) (long|short|main|ramp|site|doors|halls|upper|car|window|lane|apps)$', lambda m: f'{m[1]}-{m[2]}', p)      # "A long" must not become "along"
    return p.replace('CT ', 'C T ').replace('apps', 'apartments').replace('tuns', 'tunnels')


def plan(work):
    ids = [x['text'] for x in json.loads((work / 'templates.json').read_text(encoding='utf-8'))]
    chat_only = set(map(int, (work / 'chat_only.txt').read_text(encoding='utf-8').split())) if (work / 'chat_only.txt').exists() else set()
    sit = {}
    for t, s in rows():
        sit.setdefault(t, s)
    lines, rng = [], random.Random(5)
    for row in (work / 'spoken.tsv').read_text(encoding='utf-8').splitlines():
        i, mood, text = row.split('\t')
        tid = int(i)
        raw = ids[tid]
        if raw not in sit or mood not in MOODS or mood == 'amused' or tid in chat_only or not sit[raw].startswith(SPOKEN_SITUATIONS) or not text.strip():
            continue
        for site in ('A', 'B') if '{site}' in raw or '{alt}' in raw else ('',):
            alt = {'A': 'B', 'B': 'A', '': ''}[site]
            key = raw.strip() + (f'|{site}' if '{site}' in raw else '') + (f'|{alt}' if '{alt}' in raw else '')
            lines.append(dict(key=key, mood=mood, text=text.replace('{site}', site).replace('{alt}', alt), situation=sit[raw]))
    rank = lambda s: next((i for i, p in enumerate(FIRST) if s.startswith(p)), 99)
    rng.shuffle(lines)
    lines.sort(key=lambda x: rank(x['situation']))
    calls = [dict(key=f'place:{c}|{p.lower()}', mood=m, text=t.format(p=said_place(p)), situation='info.place') for p in places() for c, v in CALLS.items() for m, t in v]
    rng.shuffle(calls)
    first = sum(rank(x['situation']) < 5 for x in lines)
    lines[:first] = lines[:first] + calls
    head = lines[:first + len(calls)]
    rng.shuffle(head)                                               # variety inside a request keeps the voice awake
    lines[:first + len(calls)] = head
    for i, x in enumerate(lines):
        x['id'] = i
    (work / 'lines.json').write_text(json.dumps(lines, ensure_ascii=False, indent=0), encoding='utf-8')
    print(len(lines), 'lines per voice,', sum(len(x['text']) for x in lines), 'characters,', -(-len(lines) // PER_REQUEST) * len(VOICES) + -(-len(egg_lines(lines)) // PER_REQUEST), 'requests')


def egg_lines(lines):
    fit = [x for x in lines if x['situation'].startswith(EGG) and x['mood'] in EGG_MOODS and 12 <= len(x['text']) <= 90]
    random.Random(7).shuffle(fit)
    groups = {}
    for x in fit:
        groups.setdefault(x['situation'], []).append(x)
    turns = [x for i in range(max(map(len, groups.values()), default=0)) for g in groups.values() for x in g[i:i + 1]]      # some of every situation
    return turns[:EGG_LINES]


def jobs(lines):
    """Two voices take turns; the second request of a pair swaps the lines, so both voices get all of them."""
    for c in range(0, len(lines), PER_REQUEST):
        for v in range(0, len(VOICES), 2):
            for swap in (0, 1):
                yield f'{c // PER_REQUEST:03}_{VOICES[v]}_{VOICES[v + 1]}_{swap}', VOICES[v:v + 2], swap, lines[c:c + PER_REQUEST]
    egg = egg_lines(lines)
    for c in range(0, len(egg), PER_REQUEST):
        yield f'egg_{c // PER_REQUEST:03}_drama', ['egg_drama', 'egg_drama'], 0, egg[c:c + PER_REQUEST]


def request(key, pair, swap, part):
    egg = pair[0] == 'egg_drama'
    style = lambda m: EGG_STYLE + EGG_MOODS[m] if egg else BASE + MOODS[m]
    text = [{'type': 'text', 'text': x['text'] + ' <long pause>', 'annotations': [{'type': 'speech_metadata', 'style': style(x['mood']), 'speaker': 'a' if egg else 'ab'[(i + swap) % 2]}]} for i, x in enumerate(part)]
    body = {'model': MODEL, 'input': [{'type': 'user_input', 'content': text}], 'response_format': {'type': 'audio'},
            'generation_config': {'speech_config': [{'voice': 'Zubenelgenubi', 'speaker': 'a'}] if egg else [{'voice': pair[0], 'speaker': 'a'}, {'voice': pair[1], 'speaker': 'b'}]}}
    r = urllib.request.Request(URL, json.dumps(body).encode(), {'x-goog-api-key': key, 'Content-Type': 'application/json'})
    d = json.load(urllib.request.urlopen(r, timeout=600))
    found = []
    def walk(o):
        if isinstance(o, dict):
            if isinstance(o.get('data'), str) and len(o['data']) > 1000:
                found.append(base64.b64decode(o['data']))
            else:
                [walk(v) for v in o.values()]
        elif isinstance(o, list):
            [walk(v) for v in o]
    walk(d)
    return found[0], d.get('usage', {})


def record(work, keyfile, limit):
    key = Path(keyfile).read_text(encoding='utf-8-sig').strip()
    raw = work / 'raw'
    raw.mkdir(exist_ok=True)
    lines, done, tokens = json.loads((work / 'lines.json').read_text(encoding='utf-8')), 0, 0
    for name, pair, swap, part in jobs(lines):
        out = raw / f'{name}.flac'
        if out.exists():
            continue
        if done >= limit:
            break
        for attempt in range(6):
            began = time.time()
            try:
                wav, usage = request(key, pair, swap, part)
                break
            except urllib.error.HTTPError as e:
                msg = e.read().decode(errors='replace').replace(key, '***')[:400]
                print(time.strftime('%H:%M:%S'), name, e.code, msg, flush=True)
                if e.code == 429 and re.search(r'per day|daily', msg, re.I):
                    return print('daily limit reached, go on tomorrow with the same command')
                if e.code in (400, 401, 403):
                    return print('stopped')
                time.sleep(30 * (attempt + 1))
            except OSError as e:
                print(time.strftime('%H:%M:%S'), name, repr(e)[:200], flush=True)
                time.sleep(30)
        else:
            return print('too many errors, stopped')
        tmp = raw / f'{name}.wav'
        tmp.write_bytes(wav)
        subprocess.run(['ffmpeg', '-loglevel', 'error', '-y', '-i', str(tmp), str(out)], check=True, stdin=subprocess.DEVNULL)
        tmp.unlink()
        (raw / f'{name}.json').write_text(json.dumps(dict(pair=pair, swap=swap, lines=part), ensure_ascii=False), encoding='utf-8')
        done += 1
        tokens += usage.get('total_output_tokens', 0)
        print(time.strftime('%H:%M:%S'), name, f'{len(wav) / 48000:.0f} s audio in {time.time() - began:.0f} s, {tokens} tokens so far', flush=True)
        time.sleep(max(0, 21 - (time.time() - began)))              # 3 requests per minute on the free tier


if __name__ == '__main__':
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument('step', choices=('templates', 'plan', 'record', 'cut'))
    a.add_argument('work', type=Path)
    a.add_argument('--key')
    a.add_argument('--limit', type=int, default=10 ** 6)
    a = a.parse_args()
    if a.step == 'templates':
        t = sorted({t: s for t, s in rows() if '{place}' not in t}.items(), key=lambda x: x[1])
        (a.work / 'templates.json').write_text(json.dumps([dict(id=i, text=x, situation=s) for i, (x, s) in enumerate(t)], ensure_ascii=False, indent=0), encoding='utf-8')
        print(len(t))
    elif a.step == 'plan':
        plan(a.work)
    elif a.step == 'record':
        record(a.work, a.key, a.limit)
    else:
        from voicebank_cut import cut
        cut(a.work)
