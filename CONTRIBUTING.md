# Contributing to CS2 HumanBots

## Add a JSON Personality

Personalities live in `src/HumanBots/personalities.json` and are copied to plugin releases without recompilation.

Add a JSON object with the following stable fields:

```json
{
  "id": "example_neutral",
  "name": "Example Neutral",
  "role": "rifler",
  "style": "neutral",
  "description": "Short, observable playstyle.",
  "skillDelta": 0.0,
  "reactionDelta": 0.0,
  "focusScale": 1.0,
  "aggressionDelta": 0.0,
  "teamworkDelta": 0.0,
  "ecoDisciplineDelta": 0.0,
  "ignoresTeamCalls": false,
  "prefersAwp": false,
  "prefersSmgs": false,
  "prefersKits": false,
  "weightLow": 1.0,
  "weightMid": 1.0,
  "weightHigh": 1.0,
  "weightPro": 0.0,
  "ctWeaponPref": ["m4a1_silencer", "m4a1"],
  "tWeaponPref": ["ak47", "galilar"],
  "temperament": "team",
  "maxPerTeam": 2,
  "tiltAfterLosses": 0,
  "forceWeaponPref": ["ak47", "deagle"],
  "ctForceWeaponPref": ["m4a1_silencer", "deagle"],
  "saveBias": 0.10,
  "dropBias": 0.50,
  "burstScale": 1.00,
  "smokePushChance": 0.25,
  "overRotateChance": 0.10,
  "stubbornAnchorChance": 0.10,
  "knifeSprintChance": 0.85
}
```

Strictly required JSON fields:

- `id`: stable unique personality identifier.
- `role`: one of `entry`, `awper`, `rifler`, `lurker`, or `support`.

All v1.1 behavior fields are optional; omitted fields use sensible runtime defaults. Optional fields include:

- `temperament`: `"team"`, `"solo"`, `"baiter"`, or `"tilt"`.
- `maxPerTeam`: per-team personality cap (`0` = unlimited).
- `tiltAfterLosses`: consecutive losses before tilting (`0` = disabled).
- `forceWeaponPref` / `ctForceWeaponPref`: optional weapon priority arrays for eco-breaks.
- `saveBias`: post-plant saving tendency.
- `dropBias`: probability for virtual team rifle drops.
- `burstScale`: burst/tap versus spray pace multiplier.
- `smokePushChance`: push-through-smoke probability.
- `overRotateChance`: over-rotation mistake probability.
- `stubbornAnchorChance`: reluctance to leave an anchor probability.
- `knifeSprintChance`: knife-sprint probability after freeze-time.
- `crouchDuelScale`, `strafeDuelScale`, `jiggleScale`: optional combat-movement multipliers (`0–3`, default `1.0`) for duck-peeking, A-D counter-strafing between bursts, and pre-contact shoulder-jiggles.

Keep values bounded, include rank weights, and use clear, non-identifying names.

## Build

The project can compile against a local CounterStrikeSharp installation or use the compile-time stub/package setup:

```powershell
dotnet build src/HumanBots/HumanBots.csproj -c Release -o dist/HumanBots
```

For a local server runtime, set `CS2_CSS_DIR` to the CounterStrikeSharp server directory:

```powershell
dotnet build src/HumanBots/HumanBots.csproj -c Release -o dist/HumanBots -p:CS2_CSS_DIR="path\to\game\csgo\addons\counterstrikesharp"
```

## Translations

- Short READMEs: `docs/i18n/README.<code>.md`. Simplified Chinese, Russian, and Brazilian Portuguese are in the repository root. The English `README.md` is authoritative.
- Launcher: `launcher/translations.json`. Copy an existing language block, change the code, `name`, and `strings`, and keep all keys.
- Bot chat and command replies: `src/HumanBots/translations/<code>.json`. The key is the English line in the source, variable parts are placeholders such as `{place}`. Keep every key and placeholder, and write how players of that language really type. CS slang may stay English. A line without a translation is shown in English.
- New bot lines: use the plain English text in the code and add it to every translation file. Pass player names and other values as `tokens` to `TeamChat`/`AllChat` where possible.
- Server logs stay English.
- Keep commands, rank IDs, file names, and `-insecure +sv_lan 1` untranslated. The safety warning must keep its full meaning.
- When adding a language, add it to the language bar of every README.
- Check your work with `python tools/check_i18n.py` and, on Windows, `powershell -STA -File launcher/HumanBotsLauncher.ps1 -SelfTest`.

## Pull Request Checklist

- No secrets or credential data.
- No private paths, private emails, or private IP addresses.
- No sensitive employer or customer data.
- `personalities.json` remains valid JSON.
- The plugin builds deterministically from a clean output directory.
- Bot behavior stays rank-calibrated and the Pro tier has no selfish fun-strat behavior.
- MIT copyright attribution remains `Manatros`.
- Third-party changes include the applicable license notice.
- Documentation is updated together with new console fields or behavior.
