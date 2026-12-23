"""Check the translations.

READMEs: links resolve, language bars are complete, commands and safety flags survive.
Bot chat and replies: every language has the same lines and placeholders. Bot lines without a translation are listed.

Usage: python tools/check_i18n.py
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
I18N = ROOT / "docs" / "i18n"
LINK = re.compile(r"\]\(([^)\s]+)\)")
# Every translation must keep these literally.
REQUIRED = ("-insecure", "+sv_lan 1", "VAC", "FACEIT", "SECURITY_VAC.md", "CS2-Bot-Improver")
# The docs/i18n files share one layout, so their code spans must match each other.
CODE = re.compile(r"`([^`\n]+)`")

SOURCE = ROOT / "src" / "HumanBots"
PLACEHOLDER = re.compile(r"\{[a-z0-9]+\}")
STRING = re.compile(r'\$?"((?:[^"\\\n]|\\.)*)"')
# Slang that players of every language type in English, plus bare values.
UNTRANSLATED = {
    "?", "ace?!", "copium", "eco, ", "gg", "gg close", "gg wp", "ggs", "gh", "gl hf", "glhf", "hf", "ns", "ns tbh",
    "nt", "nt bro", "ty", "wp", "wp bro", "wp!!", "gj", "gn", "diff", "CLUTCH!!", "AWP {}!", "{}, -{}", "1 {}", "1 {}, {}",
}


def check_chat(errors: list[str]) -> str:
    files = sorted((SOURCE / "translations").glob("*.json"))
    if not files:
        errors.append("src/HumanBots/translations: no files")
        return "no bot chat translations"
    reference = json.loads((SOURCE / "translations" / "de.json").read_text(encoding="utf-8"))
    for path in files:
        lines = json.loads(path.read_text(encoding="utf-8"))
        for key in reference.keys() ^ lines.keys():
            errors.append(f"{path.name}: {'missing' if key in reference else 'unknown'} line '{key}'")
        for key, text in lines.items():
            if not text.strip():
                errors.append(f"{path.name}: empty translation for '{key}'")
            if set(PLACEHOLDER.findall(key)) != set(PLACEHOLDER.findall(text)):
                errors.append(f"{path.name}: placeholders differ in '{key}'")

    known = {PLACEHOLDER.sub("{}", key) for key in reference} | UNTRANSLATED
    missing = set()
    for path in SOURCE.glob("*.cs"):
        text = path.read_text(encoding="utf-8")
        for start in re.finditer(r"\bPick\((?=\s*\$?\")", text):
            depth, end = 1, start.end()
            while depth and end < len(text):
                depth += {"(": 1, ")": -1}.get(text[end], 0)
                end += 1
            for literal in STRING.findall(text[start.end():end]):
                line = re.sub(r"\{[^{}]*\}", "{}", literal)
                # Radio sound names and fragments of nested strings are not chat lines.
                if re.match(r"(sas|phoenix)\.|\W*$|\)", line) or "{(" in line:
                    continue
                parts = [part for part in line.split(" \u2014 ") if part]
                missing.update(part for part in parts if part not in known and part.rstrip() not in known)
    for line in sorted(missing):
        print("NOTE no translation, stays English:", line)
    return f"{len(files)} chat languages with {len(reference)} lines"


def main() -> int:
    errors = []
    root_files = sorted(ROOT.glob("README*.md"))
    i18n_files = sorted(I18N.glob("README.*.md"))
    files = root_files + i18n_files
    reference = None

    for path in files:
        name = path.relative_to(ROOT).as_posix()
        text = path.read_text(encoding="utf-8")
        for token in REQUIRED:
            if token not in text:
                errors.append(f"{name}: missing '{token}'")

        for link in LINK.findall(text):
            target = link.split("#")[0]
            if target and "://" not in target and not (path.parent / target).exists():
                errors.append(f"{name}: broken link {link}")

        bar = next((line for line in text.splitlines()[:12] if line.startswith("**Language:**")), None)
        if bar is None:
            errors.append(f"{name}: no language bar")
        else:
            linked = {(path.parent / link).resolve() for link in LINK.findall(bar)}
            for other in files:
                if other != path and other.resolve() not in linked:
                    errors.append(f"{name}: language bar lacks {other.name}")

        if path in i18n_files:
            code = sorted(CODE.findall(text))
            if reference is None:
                reference = (name, code)
            elif code != reference[1]:
                diff = set(code) ^ set(reference[1])
                errors.append(f"{name}: code spans differ from {reference[0]}: {sorted(diff) or 'counts'}")

    chat = check_chat(errors)
    for error in errors:
        print("ERROR", error)
    print(f"{len(files)} READMEs and {chat} checked, {len(errors)} errors")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
