# Releasing

Every version of the mod gets its own commit, tag, changelog section, history row, and GitHub release. No version is skipped or bundled into a later one.

## Version numbers

- **Patch** (1.2.1): fixes only.
- **Minor** (1.3.0): new behavior, commands, languages, or tools.
- **Major** (2.0.0): existing commands, JSON fields, or install paths stop working as before.

## Steps

1. Set `ModuleVersion` in `src/HumanBots/HumanBotsPlugin.cs`.
2. Move the `[Unreleased]` entries in `CHANGELOG.md` to `## [X.Y.Z] - YYYY-MM-DD`. Say what players notice, and list known limits.
3. Add a row to `docs/VERSIONS.md`. State honestly what was tested: build, automated checks, or real matches.
4. Update the README and docs when commands, options, or files changed.
5. Run the checks:
   ```
   python tools/release_notes.py --check
   dotnet build src/HumanBots/HumanBots.csproj -c Release -o dist/HumanBots
   ```
6. Commit as `Release vX.Y.Z: short summary`, then tag that commit: `git tag -a vX.Y.Z -m "vX.Y.Z"`.
7. Push `main`, wait for a green build, then push the tag.
8. CI builds the zip and publishes the release with the changelog section as its text. Check that the release, zip, and notes are there.

Published tags are never moved or reused. A broken release is fixed by the next patch version.

CI fails when `ModuleVersion` has no changelog section or history row, or when a tag does not match `ModuleVersion`.
