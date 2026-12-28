# HumanSkins

Fork of [CS2-Bot-Randomizer](https://github.com/ed0ard/CS2-Bot-Randomizer) at commit 028b6f7 (version 1.3.5), licence AGPL-3.0 (see LICENSE). Authors of the original: ed0ard, Misaka17032, unicbm and XBribo. Changed in December 2026 by Manatros.
It is a separate plugin. HumanBots (MIT) only talks to it through the server command `bot_skins_rank`.

Changes:
- New mode `bot_skins_mode rank` (standard): one fixed inventory per bot name, seed and rank. `random` keeps the original draw.
- Bots may own nothing: no knife, no gloves, no agent, default weapons. The original gave everything to everybody.
- New tables `skin_ranks.json`, `skin_prices.json`, `skin_names.json`. New files `BotRandomizer.Ranks.cs`, `Cosmetics/RankRoller.cs`, `Cosmetics/SkinTables.cs`, `Cosmetics/Draw.cs`, `tools/build_price_table.mjs`.
- Real wear values instead of nearly always Factory New (rank mode).
- StatTrak on weapons and knives: item quality 9 (knives stay 3) and the attributes `kill eater` and `kill eater score type`. The number does not count up during a match.
- Knife and gloves stay the same when a bot changes the side (rank mode). The agent belongs to the side.
- A bot that gets a new rank changes at the round start. Knife and gloves he no longer owns are taken away.
- New commands `bot_skins_rank`, `bot_skins_show`, `bot_skins_reload`, `bot_skins_check`; new cvars `bot_skins_mode`, `bot_skins_default_rank`, `bot_skins_seed`.
- Built against CounterStrikeSharp 1.0.380 (original 1.0.378). No debug files.

Unchanged: the signatures, the item views for new weapons (a dropped weapon keeps the look of the first owner), `cosmetic_catalog.json` and `charm_placements.json`.

Item names and the StatTrak list come from [cs2-lib](https://github.com/ianlucas/cs2-lib) (MIT, see NOTICE-cs2-lib.txt). The StatTrak attributes follow [cs2-css-inventory-simulator](https://github.com/ianlucas/cs2-css-inventory-simulator) (MIT).
