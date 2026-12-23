"""Check the translated READMEs: links resolve, language bars are complete, commands and safety flags survive.

Usage: python tools/check_i18n.py
"""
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

    for error in errors:
        print("ERROR", error)
    print(f"{len(files)} READMEs checked, {len(errors)} errors")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
