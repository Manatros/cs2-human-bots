# Third-Party Notices

## cs2-human-bots

All original code, scripts, and documentation in `cs2-human-bots` are authored by **Manatros** and licensed under the MIT License in `LICENSE`, **except** `src/BotControllerApi.Stub/`, which is licensed separately under **AGPL-3.0-only** (`src/BotControllerApi.Stub/LICENSE`).

This repository ships no upstream Valve, CounterStrikeSharp, BotController, CS2-Bot-Improver, Metamod, or demoparser binaries.

## CS2-Bot-Controller (`BotControllerApi`)

- Project: <https://github.com/XBribo/CS2-Bot-Controller>
- Author: XBribo and contributors
- License: AGPL-3.0-only (from v0.4.8 onwards)
- Use: Public `botcontroller:api` runtime capability (`IBotControllerApi`).

### Compile-Time Stub (`src/BotControllerApi.Stub/`)

`src/BotControllerApi.Stub/BotControllerApi.cs` is derived from `BotControllerApi` 0.9.2 (`XBribo/CS2-Bot-Controller`, AGPL-3.0-only) and reduced by Manatros to pure compile-time interface, enum, and struct declarations so CI and contributors can build without local server DLLs. That directory is licensed under **AGPL-3.0-only** (full text in `src/BotControllerApi.Stub/LICENSE`) and is excluded from runtime output (`Private=false`, `ExcludeAssets=runtime`); release packages never include a stub DLL.

## CS2-Bot-Improver

- Project: <https://github.com/ed0ard/CS2-Bot-Improver>
- License: AGPL-3.0
- Use: Upstream bot ecosystem bundling `XBribo/CS2-Bot-Controller`, `BotAimImprover`, and `NadeSystem`.

CS2 HumanBots interacts with CS2-Bot-Improver only at runtime through public server commands and the `botcontroller:api` capability. It does not repackage or redistribute upstream binaries or implementation code.

## CounterStrikeSharp

- Project: <https://github.com/roflmuffin/CounterStrikeSharp>
- License: GPL-3.0 with Plugin Exception (verified on v1.0.380: permits plugins and software referencing published `.NET` packages to be licensed under MIT or other licenses).
- Use: Server plugin runtime API (`CounterStrikeSharp.API`).

## Metamod:Source

- Project: <https://www.sourcemm.net/>
- License: zlib
- Use: Server-side plugin loading framework.

## demoparser2

- Project: <https://github.com/LaihoE/demoparser>
- License: MIT
- Use: Optional `.dem` replay parsing in `tools/demo_bench.py`.

## CS2-Adjust-for-BOT-Improve (Parameter Reference)

- Project: <https://github.com/yukilove193/CS2-Adjust-for-BOT-Improve>
- Author: TobyLee (`yukilove193`)
- License: MIT
- Use: Reference documentation of CS2 native aim-spring and vision cvar symptom mappings (`nav_smooth_spring_yaw_rotation_speed`, `bot_max_vision_distance_override`, `nav_potentially_visible_dot_tolerance`, and KV3 aim-spring parameters) informing clean-room rank tuning in `HumanBots.CombatIntel.cs` and `tools/rank_vpk_tuner.py`.

## Trademarks & Non-Affiliation

Unofficial community project. Not affiliated with, endorsed by, or approved by Valve Corporation, Counter-Strike 2, HLTV, BLAST, Leetify, Refrag, or any other named party. All trademarks and game assets belong to their respective owners and are not covered by this repository's MIT License.
