"""Cuts the long recordings of voicebank.py into single lines and checks the words with Whisper (faster-whisper, model small.en)."""
import difflib, json, os, re, subprocess, time
import numpy as np

RATE = 24000
if os.name == 'nt':                             # the CUDA 12 files of Ollama, if there are any
    d = os.path.join(os.environ.get('LOCALAPPDATA', ''), 'Programs/Ollama/lib/ollama/cuda_v12')
    if os.path.isdir(d):
        os.add_dll_directory(d)
        os.environ['PATH'] = d + os.pathsep + os.environ['PATH']
NUM = dict(zip('0 1 2 3 4 5 6 7 8 9 10 20 30 40 50 60'.split(), 'zero one two three four five six seven eight nine ten twenty thirty forty fifty sixty'.split()))
SAME = {'okay': 'ok', 'alright': 'all right', 'gonna': 'going to', 'wanna': 'want to', 'gotta': 'got to', 'yep': 'yeah', 'yup': 'yeah', 'uh': '', 'um': '', 'hmm': '', 'mhm': '', 'mm': '', 'oh': '', 'ah': '', 'versus': 'v', 'cause': 'because'}


def words(t):
    t = re.sub(r'<[^>]*>', ' ', t.lower()).replace('’', "'").replace('-', ' ')
    t = re.sub(r"[^a-z0-9' ]", ' ', t).replace("'", '')
    return [y for w in t.split() for y in SAME.get(NUM.get(w, w), NUM.get(w, w)).split()]


def load(f, rate=RATE):
    r = subprocess.run(['ffmpeg', '-loglevel', 'error', '-i', str(f), '-ar', str(rate), '-ac', '1', '-f', 'f32le', '-'], capture_output=True, stdin=subprocess.DEVNULL, check=True)
    return np.frombuffer(r.stdout, 'f4')


def align(want, heard):
    """Position of every wanted word in the list of heard words (or None)."""
    pos = [None] * len(want)
    for a, b, n in difflib.SequenceMatcher(None, want, heard, autojunk=False).get_matching_blocks():
        for k in range(n):
            pos[a + k] = b + k
    return pos


def pieces(x, lines, W):
    """[(line, first sample, last sample, heard text)] - borders lie in the longest silence between two lines."""
    env = np.sqrt(np.convolve(x ** 2, np.ones(240) / 240, 'same'))[::120]          # 5 ms steps
    quiet = env < max(0.004, np.percentile(env, 95) * 0.02)
    edges = np.flatnonzero(np.diff(np.r_[0, quiet.astype(int), 0]))
    gaps = [(a * 120, b * 120) for a, b in zip(edges[::2], edges[1::2]) if b - a >= 40]     # 0.2 s and longer
    segs, _ = W.transcribe(np.interp(np.arange(0, len(x), RATE / 16000), np.arange(len(x)), x).astype('f4'), language='en', beam_size=2, word_timestamps=True, condition_on_previous_text=False)
    heard = [(w, h.start * RATE, h.end * RATE) for s in segs for h in s.words for w in words(h.word)]
    want = [(w, i) for i, l in enumerate(lines) for w in words(l['text'])]
    pos = align([w for w, _ in want], [h[0] for h in heard])
    first, last = {}, {}
    for (_, i), p in zip(want, pos):
        if p is not None:
            first.setdefault(i, p)
            last[i] = p
    cuts = {}
    for i in range(len(lines) - 1):
        if i in last and i + 1 in first:
            a, b = heard[last[i]][1], heard[first[i + 1]][2]
            inside = [g for g in gaps if g[1] > a and g[0] < b]
            if inside:
                cuts[i] = max(inside, key=lambda g: g[1] - g[0])
    out = []
    for i, l in enumerate(lines):
        a = 0 if i == 0 else cuts[i - 1][1] if i - 1 in cuts else None
        b = len(x) if i == len(lines) - 1 else cuts[i][0] if i in cuts else None
        if a is None or b is None or b <= a:
            continue
        got = [h[0] for h in heard if a - 2400 <= (h[1] + h[2]) / 2 <= b + 2400]
        out.append((l, max(0, int(a) - 720), min(len(x), int(b) + 1920), got))
    return out


def good(line, got, seconds):
    want = words(line['text'])
    if not want:
        return True
    a, b = ''.join(want), ''.join(got)                   # letters, so "one long" and "along" are nearly the same
    limit = 0.6 if len(want) <= 3 else 0.72
    return difflib.SequenceMatcher(None, a, b, autojunk=False).ratio() >= limit and 0.25 + 0.05 * len(want) < seconds < 2.5 + 0.75 * len(want)


def cut(work):
    from faster_whisper import WhisperModel
    import soundfile as sf
    try:
        W = WhisperModel('small.en', device='cuda', compute_type='float32')
        W.transcribe(np.zeros(16000, 'f4'))
    except Exception as e:
        print('no graphics card, slower on the processor:', str(e)[:120])
        W = WhisperModel('small.en', device='cpu', compute_type='int8', cpu_threads=2)
    total = kept = 0
    for meta in sorted((work / 'raw').glob('*.json')):
        report = work / 'clips' / f'{meta.stem}.json'
        if report.exists():
            continue
        t, m = time.time(), json.loads(meta.read_text(encoding='utf-8'))
        x, bad, ok = load(meta.with_suffix('.flac')), [], []
        full = load(meta.with_suffix('.flac'), 2 * RATE)                # the game needs 48 kHz
        found = pieces(x, m['lines'], W)
        for l, a, b, got in found:
            k = next(i for i, y in enumerate(m['lines']) if y is l)
            voice = m['pair'][(k + m['swap']) % 2].lower()
            if not good(l, got, (b - a) / RATE):
                bad.append([l['text'], ' '.join(got), round((b - a) / RATE, 2)])
                continue
            folder = work / 'clips' / voice
            folder.mkdir(parents=True, exist_ok=True)
            sf.write(folder / f"{l['id']:05}.wav", full[2 * a:2 * b], 2 * RATE, subtype='PCM_16')
            ok.append(l['id'])
        report.write_text(json.dumps(dict(ok=ok, bad=bad), ensure_ascii=False, indent=0), encoding='utf-8')
        total += len(m['lines']); kept += len(ok)
        print(f'{meta.stem}: {len(ok)} of {len(m["lines"])} lines, {len(bad)} wrong, {time.time() - t:.0f} s', flush=True)
        for b in bad[:4]:
            print('   ', b)
    print(f'{kept} of {total}')
