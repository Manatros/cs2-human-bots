# Version History

One row per version. Details are in [CHANGELOG.md](../CHANGELOG.md), downloads on the [releases page](https://github.com/Manatros/cs2-human-bots/releases). How a version is made: [RELEASING.md](RELEASING.md).

| Version | Date | Source | What changed | Tested |
|---|---|---|---|---|
| 1.6.0 | 2026-12-24 | tag `v1.6.0` | AI voices over voice chat, site plans the bots really walk, clearer calls, normal field of view and hearing, HumanNades | Build and CI; 36 engine tests. Five live bot matches with 24 rounds each on the last candidate (Dust2, Mirage, Inferno, Nuke, a custom map; 5k to pro) without exceptions or open placeholders: 118 of 120 T rounds had a call that names a site, 57 of 58 plants were on the called site. After those matches one line in the voice sending was fixed, and voices were then recorded in a real client on Mirage and understood by speech recognition. In a client, bots noticed 1 of 23 silent approaches from behind, with the old senses 4 of 23. That sample is too small to prove a difference. Not played by a human yet. |
| 1.5.0 | 2026-12-24 | tag `v1.5.0` | New dialogue system with 5,595 English lines and 370 short conversations; bots react to each other | Build and CI; 34 engine tests; five live bot matches with 24 rounds each (two maps, three ranks) without exceptions or open placeholders. Voicelines and chat not checked by a human player. |
| 1.4.0 | 2026-12-23 | tag `v1.4.0` | Bot chat and command replies in 17 languages, `humanbots_lang`, `!botlang` | Build and CI; every translated line replayed through the translator, plus 1,272 chat lines from real match logs in German. Two live matches with 6 rounds each (German, Arabic), no crash. In-game chat of a human player not tested. |
| 1.3.0 | 2026-12-23 | tag `v1.3.0` | Team orders by ping, radio and chat, match control from chat, presets, Windows launcher, 17 languages for README and launcher, optional local LLM caller | Build and CI; 12 live matches with 24 rounds each, no crash. The last loss-counter fix was only built. Orders were not tested by a human player. [Known limits](../CHANGELOG.md) |
| 1.2.0 | 2026-12-23 | tag `v1.2.0` | Learned macro strats, fake plants and other micro plays, 1vX clutch system, radio voicelines, more callouts | Build and CI; live calibration matches together with 1.1.0 |
| 1.1.0 | 2026-12-23 | tag `v1.1.0` | First public release: calibrated ranks, 19 personalities, mixed-rank stacks, combat movement, offline sandbox, server installer | Build and CI; live calibration matches |
| 1.0.0 | 2026-12-23 | not published | Internal preview, replaced by 1.1.0 before the repository went public. No tag and no download. | Local only |

To compare two versions: `git diff v1.1.0 v1.2.0`, or `https://github.com/Manatros/cs2-human-bots/compare/v1.1.0...v1.2.0`.
