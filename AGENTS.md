# Rules for contributors and coding agents

- **Every version is catalogued** (project rule since 2026-12-23): own commit, tag, changelog section, row in `docs/VERSIONS.md`, and GitHub release. Follow [docs/RELEASING.md](docs/RELEASING.md). Never bundle two versions or move a published tag.
- Work that is not released yet goes under `[Unreleased]` in `CHANGELOG.md`.
- Before you change `ModuleVersion`, check `docs/VERSIONS.md` and open branches so two people do not use the same number.
- State what was really tested. A successful build is not a match test.
- No real names, private emails, local paths, private IP addresses, or credentials. The author is `Manatros`.
- Never modify a real Steam CS2 installation. Launchers keep `-insecure +sv_lan 1`.
- Server log lines are parsed by `tools/metrics_ext.py`. Keep them in English and keep their format.
- Personality fields, build, and pull request checklist: [CONTRIBUTING.md](CONTRIBUTING.md).

## Bot behavior and releases (2026-12-28, project owner, bot architecture review)
- Preserve personal and team information boundaries. Track source, time, expiry and scope of every observation, including C4, sound, cleared rooms and utility. No hidden live positions. Rank controls response and trust. Use only legal player actions and inventory.
- After losing sight, keep the visible re-peek angle through a one-second re-peek unless a higher threat or objective interrupts. Recheck from the current eye position. Never follow a concealed enemy through cover. Choose holds with sight and a reachable retreat.
- Before adding behavior, check existing rules and owners, document arbitration, cancellation, fallback, regression evidence and rollback. Include ranked demo calibration, isolated bot matches and a client recording for voice changes. Preserve every published version and its downloadable history under RELEASING.md.
