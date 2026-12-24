"""Lint dialogue packs. All names, limits and token rules come from schema.json.

Usage: python lint_packs.py [pack folder or files] [--schema schema.json] [--table] [--near]
Exit code 1 if there is an error. Warnings never fail the run.
"""
import argparse
import json
import re
import sys
from collections import defaultdict
from difflib import SequenceMatcher
from pathlib import Path

HERE = Path(__file__).resolve().parent.parent
TOKEN = re.compile(r"\{([^{}]*)\}")
PACK_KEYS = {"pack", "lang", "about", "lines", "exchanges"}
LINE_KEYS = {"id", "situation", "tiers", "moods", "personas", "when", "weight", "voice", "text"}
EXCHANGE_KEYS = {"id", "situation", "tiers", "when", "weight", "turns"}
TURN_KEYS = {"speaker", "delay", "moods", "personas", "chance", "voice", "text"}

# Whole words, "*" matches the rest of the word. Rule 2 of the pack rules: clean, no real people, no cheat claims.
BLOCKED = """
fuck* shit* bitch* bastard* asshole* arse* cunt* dick* cock cocks pussy piss* crap whore* slut* fag* dyke tranny nigg* chink*
retard* spast* autis* cripple* moron* idiot* stupid dumb* imbecil* psycho* schizo* bipolar
kys suicid* rape* molest* murder* terroris* nazi* hitler* jew* muslim* christian* gay* lesbian* homo* sex* porn* nude* boob* horny
russian* ukrain* polish turk* german* french* american* brazil* chinese* indian* arab* african* asian* mexican* gypsy
trump biden putin election* republican* democrat* communis* fascis*
mother* mum mums sister* wife
aimbot* wallhack* wh cheater* cheating hacker* hacking hacks spinbot* esp vacban*
s1mple zywoo niko donk m0nesy navi faze vitality g2 astralis liquid mouz fnatic shroud faceit esea nvidia redbull
""".split()
BLOCKED_RE = re.compile(r"(?<![a-z0-9])((?:your|ur|yo|his) mom\w*|team (?:spirit|heroic)|" + "|".join(re.escape(w).replace(r"\*", r"\w*") for w in BLOCKED) + r")(?![a-z0-9])", re.I)

# "natural split": one of these is always true when the situation comes up, so the lines together cover it.
SPLITS = [{"match_point_us", "match_point_them"}, {"side_t", "side_ct"}, {"first_half", "second_half"}]


class Report:
    def __init__(self):
        self.errors, self.warnings = [], []

    def error(self, where, text):
        self.errors.append(f"ERROR {where}: {text}")

    def warn(self, where, text):
        self.warnings.append(f"warn  {where}: {text}")


def as_list(value):
    return value if isinstance(value, list) else [value]


def normalize(text):
    return re.sub(r"[^a-z0-9{}']+", " ", text.lower()).strip()


class Linter:
    def __init__(self, schema):
        self.s = schema
        self.report = Report()
        self.ids = {}
        self.texts = []  # (situation, tiers, speaker index, text, where, conditional)
        self.coverage = defaultdict(lambda: defaultdict(int))
        self.conditional = defaultdict(lambda: defaultdict(int))
        self.exchanges = defaultdict(int)

    def check_names(self, where, entry, key, allowed):
        value = entry.get(key, [])
        if not isinstance(value, list):
            self.report.error(where, f"'{key}' must be a list")
            return []
        for x in value:
            name = x[1:] if key == "when" and isinstance(x, str) and x.startswith("!") else x
            if name not in allowed:
                self.report.error(where, f"unknown value '{x}' in '{key}'")
        if len(set(map(str, value))) != len(value):
            self.report.warn(where, f"duplicate value in '{key}'")
        return value

    def check_number(self, where, entry, key, low, high):
        if key in entry and not (isinstance(entry[key], (int, float)) and low <= entry[key] <= high):
            self.report.error(where, f"'{key}' must be a number from {low} to {high}")

    def check_voice(self, where, entry):
        if entry.get("voice", "") and entry["voice"] not in self.s["voices"]:
            self.report.error(where, f"unknown voice '{entry['voice']}'")

    def check_text(self, where, text, spec):
        limits, tokens = self.s["limits"], self.s["tokens"]
        if not isinstance(text, str) or not text.strip():
            self.report.error(where, "empty text")
            return
        where = f"{where} '{text}'"
        if text != text.strip() or "  " in text:
            self.report.error(where, "stray spaces")
        if not text.isascii() or not text.isprintable():
            self.report.error(where, "ASCII only")
        allowed = set(self.s["commonTokens"]) | set(spec.get("tok", []))
        length = len(TOKEN.sub("", text))
        for token in TOKEN.findall(text):
            if token not in tokens:
                self.report.error(where, f"unknown token {{{token}}}")
            elif token not in allowed:
                self.report.error(where, f"{{{token}}} is never filled in this situation")
            length += tokens.get(token, 0)
        if TOKEN.sub("", text).count("{") or TOKEN.sub("", text).count("}"):
            self.report.error(where, "broken token")
        if length > limits["maxLength"]:
            self.report.error(where, f"{length} characters after expansion, limit {limits['maxLength']}")
        if hit := BLOCKED_RE.search(TOKEN.sub(" ", text)):
            self.report.error(where, f"blocked word '{hit[0]}'")

    def common(self, where, entry, keys):
        """Checks shared by lines and exchanges. Returns the situation spec and the tiers it really reaches."""
        for key in entry:
            if key not in keys:
                self.report.error(where, f"unknown key '{key}'")
        if not isinstance(entry.get("id"), str) or not entry["id"]:
            self.report.error(where, "missing id")
        elif entry["id"] in self.ids:
            self.report.error(where, f"id also used in {self.ids[entry['id']]}")
        else:
            self.ids[entry["id"]] = where
        tiers = self.check_names(where, entry, "tiers", self.s["tiers"]) or self.s["tiers"]
        self.check_names(where, entry, "when", self.s["conditions"])
        limits = self.s["limits"]
        self.check_number(where, entry, "weight", limits["minWeight"], limits["maxWeight"])
        spec = self.s["situations"].get(entry.get("situation"))
        if spec is None:
            self.report.error(where, f"unknown situation '{entry.get('situation')}'")
            return None, []
        reach = [t for t in tiers if t in (spec.get("tiers") or self.s["tiers"])]
        if not reach:
            self.report.error(where, f"tiers {tiers} never occur in {entry['situation']}")
        return spec, reach

    def add_texts(self, where, entry, texts, spec, reach, speaker, conditions):
        name = entry["situation"]
        for text in as_list(texts):
            self.check_text(where, text, spec)
            if not isinstance(text, str):
                continue
            self.texts.append((name, reach, speaker, text, where))
            if speaker == 0:
                for tier in reach:
                    self.coverage[name][tier] += 1
                    if conditions:
                        self.conditional[name][tier] += 1
                self.coverage[name]["all"] += 1

    @staticmethod
    def is_conditional(when):
        return bool(when) and not any(set(when) <= split for split in SPLITS)

    def lint_line(self, where, entry):
        spec, reach = self.common(where, entry, LINE_KEYS)
        self.check_names(where, entry, "moods", self.s["moods"])
        self.check_names(where, entry, "personas", self.s["personas"])
        self.check_voice(where, entry)
        if "text" not in entry or entry["text"] == []:
            self.report.error(where, "no text")
        elif spec:
            narrow = self.is_conditional(entry.get("when")) or entry.get("moods") or entry.get("personas")
            self.add_texts(where, entry, entry["text"], spec, reach, 0, narrow)

    def lint_exchange(self, where, entry):
        spec, reach = self.common(where, entry, EXCHANGE_KEYS)
        turns, limits = entry.get("turns"), self.s["limits"]
        if not isinstance(turns, list) or not limits["minTurns"] <= len(turns) <= limits["maxTurns"]:
            self.report.error(where, f"needs {limits['minTurns']} to {limits['maxTurns']} turns")
            return
        previous = ""
        for i, turn in enumerate(turns):
            at = f"{where} turn {i + 1}"
            if not isinstance(turn, dict):
                self.report.error(at, "must be an object")
                continue
            for key in turn:
                if key not in TURN_KEYS:
                    self.report.error(at, f"unknown key '{key}'")
            speaker = turn.get("speaker", "a")
            if speaker not in ("a", "b", "c", "e"):
                self.report.error(at, f"unknown speaker '{speaker}'")
            if i == 0 and speaker != "a":
                self.report.error(at, "the first speaker must be 'a'")
            if speaker == previous:
                self.report.warn(at, f"'{speaker}' talks twice in a row")
            previous = speaker
            if spec:
                if speaker == "e" and spec.get("ch") != "all":
                    self.report.error(at, "'e' only talks in all chat")
                if speaker == "b" and "b" not in spec.get("tok", []):
                    self.report.error(at, f"this situation has no '{speaker}'")
            self.check_names(at, turn, "moods", self.s["moods"])
            self.check_names(at, turn, "personas", self.s["personas"])
            self.check_voice(at, turn)
            self.check_number(at, turn, "chance", 0, 1)
            delay = turn.get("delay")
            if delay is not None and not (isinstance(delay, list) and len(delay) == 2 and 0 <= delay[0] <= delay[1] <= 15):
                self.report.error(at, "'delay' must be [min, max] from 0 to 15")
            if not turn.get("text"):
                self.report.error(at, "no text")
            elif spec:
                self.add_texts(at, entry, turn["text"], spec, reach, i, True)
        if spec:
            self.exchanges[entry["situation"]] += 1

    def lint_file(self, path):
        try:
            pack = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as ex:
            self.report.error(path.name, f"not readable: {ex}")
            return
        if not isinstance(pack, dict):
            self.report.error(path.name, "top level must be an object")
            return
        for key in pack:
            if key not in PACK_KEYS:
                self.report.error(path.name, f"unknown key '{key}'")
        for key in ("pack", "lang"):
            if not isinstance(pack.get(key), str):
                self.report.error(path.name, f"missing '{key}'")
        for key, check in (("lines", self.lint_line), ("exchanges", self.lint_exchange)):
            for i, entry in enumerate(as_list(pack.get(key, []))):
                if not isinstance(entry, dict):
                    self.report.error(f"{path.name} {key}[{i}]", "must be an object")
                    continue
                check(f"{path.name} {entry.get('id', f'{key}[{i}]')}", entry)

    def lint_duplicates(self, near):
        seen = {}
        by_situation = defaultdict(list)
        for name, reach, speaker, text, where in self.texts:
            key = normalize(text) or text
            if key in seen:
                other_name, other_where = seen[key]
                # The match memory covers the whole match, so the same text may never appear twice.
                (self.report.error if other_name == name else self.report.warn)(where, f"'{text}' is also in {other_where}")
            else:
                seen[key] = (name, where)
                by_situation[name].append((key, text, where))
        pairs = 0
        for name, items in by_situation.items():
            for i, (key, text, where) in enumerate(items):
                for other, other_text, other_where in items[i + 1:]:
                    if min(len(key), len(other)) < 9 or abs(len(key) - len(other)) > 6:
                        continue
                    match = SequenceMatcher(None, key, other, autojunk=False)
                    if match.real_quick_ratio() > 0.88 and match.quick_ratio() > 0.88 and match.ratio() > 0.88:
                        pairs += 1
                        if near:
                            self.report.warn(where, f"'{text}' is close to '{other_text}' ({other_where})")
        return pairs

    def lint_coverage(self):
        limits = self.s["limits"]
        for name, spec in self.s["situations"].items():
            tiers = spec.get("tiers") or self.s["tiers"]
            total = self.coverage[name]["all"]
            if total < limits["minPerSituation"]:
                self.report.error(name, f"{total} first lines, minimum {limits['minPerSituation']}")
            elif spec.get("freq") and total < limits["warnFrequent"]:
                self.report.warn(name, f"{total} first lines, a frequent situation should have {limits['warnFrequent']}")
            for tier in tiers:
                have, narrow = self.coverage[name][tier], self.conditional[name][tier]
                if have < limits["minPerTier"]:
                    self.report.error(name, f"{have} first lines for {tier}, minimum {limits['minPerTier']}")
                elif have - narrow < limits["minPerTier"] // 2:
                    self.report.warn(name, f"only {have - narrow} of {have} lines for {tier} fit without conditions, mood, persona or partner")

    def table(self):
        tiers = self.s["tiers"]
        print(f"{'situation':26}{'texts':>6}" + "".join(f"{t:>7}" for t in tiers) + f"{'talks':>7}")
        for name, spec in self.s["situations"].items():
            used = spec.get("tiers") or tiers
            row = "".join(f"{self.coverage[name][t] if t in used else '-':>7}" for t in tiers)
            print(f"{name:26}{self.coverage[name]['all']:>6}{row}{self.exchanges[name]:>7}")


def main():
    default_schema = next((p for p in (HERE / "src/schema.json", HERE / "src/HumanBots/schema.json") if p.exists()), HERE / "src/schema.json")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("packs", nargs="*", type=Path, default=[HERE / "packs"])
    parser.add_argument("--schema", type=Path, default=default_schema)
    parser.add_argument("--table", action="store_true", help="print the coverage per situation and tier")
    parser.add_argument("--near", action="store_true", help="list every pair of similar texts")
    args = parser.parse_args()

    linter = Linter(json.loads(args.schema.read_text(encoding="utf-8")))
    files = [f for p in args.packs for f in (sorted(p.glob("*.json")) if p.is_dir() else [p])]
    if not files:
        print("ERROR no packs found")
        return 1
    for path in files:
        linter.lint_file(path)
    pairs = linter.lint_duplicates(args.near)
    linter.lint_coverage()
    if args.table:
        linter.table()
    report = linter.report
    for line in report.errors + report.warnings:
        print(line)
    print(f"{len(files)} packs, {len(linter.texts)} texts, {sum(linter.exchanges.values())} exchanges, "
          f"{len(linter.coverage)} situations, {pairs} similar pairs: {len(report.errors)} errors, {len(report.warnings)} warnings")
    return 1 if report.errors else 0


if __name__ == "__main__":
    sys.exit(main())
