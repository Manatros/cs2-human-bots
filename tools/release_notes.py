"""Print the changelog section of a version, or check that the current version is documented.

Usage: python tools/release_notes.py v1.2.0
       python tools/release_notes.py --check
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(name: str) -> str:
    return (ROOT / name).read_text(encoding="utf-8")


def section(version: str) -> str:
    match = re.search(
        rf"^## \[{re.escape(version)}\] - \d{{4}}-\d{{2}}-\d{{2}}\n(.*?)(?=^## \[|\Z)", read("CHANGELOG.md"), re.M | re.S
    )
    text = match.group(1).strip() if match else ""
    if not text:
        sys.exit(f"CHANGELOG.md has no dated section for {version}")
    return text


def main() -> None:
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    if sys.argv[1] != "--check":
        sys.stdout.reconfigure(encoding="utf-8")
        print(section(sys.argv[1].removeprefix("v")))
        return
    found = re.search(r'ModuleVersion => "([^"]+)"', read("src/HumanBots/HumanBotsPlugin.cs"))
    if not found:
        sys.exit("ModuleVersion not found")
    version = found.group(1)
    section(version)
    history = read("docs/VERSIONS.md")
    for documented in re.findall(r"^## \[(\d[^\]]*)\]", read("CHANGELOG.md"), re.M):
        if f"| {documented} |" not in history:
            sys.exit(f"docs/VERSIONS.md has no row for {documented}")
    print(f"version {version} is documented")


if __name__ == "__main__":
    main()
