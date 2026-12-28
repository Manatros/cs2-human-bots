# HumanSkins: skins by rank

Every bot gets one fixed inventory that fits its rank. A Silver usually has default weapons or skins for a few cents, a Global often a knife and gloves. Expensive skins exist at every rank, they only become more likely.

HumanSkins is a modified [CS2-Bot-Randomizer](https://github.com/ed0ard/CS2-Bot-Randomizer) (AGPL-3.0, see [CHANGES.md](CHANGES.md)). It replaces `BotRandomizer.dll` of CS2-Bot-Improver.

## Only for local servers

Skins on bots work only with `"FollowCS2ServerGuidelines": false` in `addons/counterstrikesharp/configs/core.json`. This plugin never changes that file. Valve's server guidelines forbid plugins that show items a player does not own, and a game server token (GSLT) can be banned for it. So use it only on your own PC with `-insecure +sv_lan 1` and **without a server token**. Never on a public server.

## Install

Copy the content of the folder `BotRandomizer` over `addons/counterstrikesharp/plugins/BotRandomizer`. Keep the old folder as a backup outside of `plugins`. There may be only one of both plugins. Build it yourself:

```
dotnet build src/HumanSkins/BotRandomizer.csproj -c Release -o dist/HumanSkins
```

## Settings

| Server console | Meaning |
|---|---|
| `bot_skins_mode rank` | skins by rank (standard). `random` is the original behaviour: everybody has a knife, gloves and skins on all weapons |
| `bot_skins_default_rank p15k` | rank of bots nobody named a rank for: `p5k` to `p25k`, `c_s2` to `c_ge`, `pro` or a Premier rating like `12000` |
| `bot_skins_seed 0` | another value gives all bots other inventories |
| `bot_skins_show` | what every bot owns, with rough prices |
| `bot_skins_reload` | read the tables again after a change |
| `br_reroll [all\|slot]` | new inventory for the next spawn, as in the original |
| `bot_skins_rank <slot> <rank>` | sent by HumanBots at every round start |
| `bot_skins_check` | for tests: the paint the engine has stored in each weapon |

With HumanBots the rank comes from there, for each bot separately. Without HumanBots the value of `bot_skins_default_rank` counts. `humanbots_rank` in the console is heard too, so the first round is right as well.

## How a bot gets its things

1. The name of the bot, `bot_skins_seed` and the rank decide everything. The same bot has the same skins in every round and every match. At a higher rank he owns the same or more.
2. First comes how much he spends compared with others of his rank. Each item follows 70 % from that and 30 % from chance (`playerShare`). One in ten spends on the knife and the weapons independently (`splitTaste`), so a knife for 1000 USD with default rifles happens, but rarely.
3. A weapon without a skin stays default. The price class decides, then rarity, wear, supply and popular finishes choose the skin.
4. Dropped weapons keep the look of the first owner.

## Tables

- `skin_ranks.json`: shares per rank. **They are an estimate.** No source publishes skins per Premier band. The direction and the spread follow published figures for CS:GO, today's prices and the loadouts of pros.
- `skin_prices.json`: rough prices in USD. One rule per rarity and wear, plus single lines for finishes in another price range. State of the prices: see `source` in the file. The plugin never asks the network.
- `skin_names.json`: names and which finishes exist with StatTrak.

A weapon that has nothing in the drawn price class takes the next cheaper one. There is no P250 for 1000 USD.

`skin_ranks.json` counts Premier 5000 as the band 5-10k and 25000 as 25k+.

Tests without the game: `dotnet run -c Release` in `tests/SkinTests`.
