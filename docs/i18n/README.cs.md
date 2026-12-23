**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · **Čeština** · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Boti pro CS2, kteří hrají jako lidé, nastavení podle ranku

Boti pro Counter-Strike 2 vyladění podle skutečných dem z režimů Premier a Competitive: 13 úrovní ranku, 19 osobností, týmy se smíšenými ranky a offline instalace oddělená od složky Steamu.

*Zkrácená verze. Úplným zdrojem je [anglické README](../../README.md).*

> **Pouze pro offline hraní.** Neoficiální komunitní projekt, neschválený společností Valve. Používáš ho na vlastní riziko. **Nikdy** mod neinstaluj do skutečné složky Steamu a **nikdy** ho nepoužívej na serverech chráněných VAC ani na platformách jako FACEIT. Instalátor vytvoří oddělenou kopii a launcher hru vždy spouští s `-insecure +sv_lan 1`. Nejdřív si přečti [SECURITY_VAC.md](../../SECURITY_VAC.md).

## Co boti umí

- **Kalibrace podle skutečných dem:** podíl headshotů, granáty na kolo, poškození granáty, vzdálenost soubojů a trady se porovnávají se zápasy lidí.
- **19 osobností:** agresivní, neutrální a defenzivní hráči v pěti rolích a k tomu typické postavy ze SoloQ. Upravíš je v `personalities.json`.
- **Smíšené týmy:** hráči od 5k do 25k v jednom týmu, jako ve skutečné partě kamarádů.
- **Lidská rozhodnutí:** faky, clutche, eco kola, předávání zbraní a chyby odpovídající ranku.
- **Pokyny přes chat nebo ping:** řekni spoluhráčům, kam jít, bez otevírání konzole.
- **Vlastní mapy:** testuj s boty mapy z Workshopu i ty, které sám vytvoříš.

## Rychlý start (Windows)

1. Stáhni a rozbal [ZIP s vydáním](https://github.com/Manatros/cs2-human-bots/releases) a [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Spusť `launcher\Launch-HumanBots.bat` (od v1.3.0) a nastav sandbox. Zabere asi 500 MB a musí být na stejném disku NTFS jako CS2.
3. Vyber mapu a preset a spusť offline hru.

Bez launcheru použij PowerShell v rozbalené složce:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Ranky a presety

| Skupina | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Pro** | `pro` |
| **Presety** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Příkazy v herním chatu (od v1.3.0)

| Příkaz | Účinek |
|---|---|
| `!a` `!b` `!mid` | Útok na A, B nebo střed |
| `!fake a` `!fake b` `!split a` `!split b` | Předstíraný útok nebo rozdělení přes střed |
| `!eco` `!force` `!save` | Eco, force buy nebo uchování zbraní |
| `!drop` | Požádat spoluhráče o zbraň |
| `!auto` | Boti se znovu rozhodují sami |
| `!rank p15k` | Změna ranku (jen hostitel/admin) |
| `!preset friendgroup` | Načtení presetu (jen hostitel/admin) |
| `!bots` | Zobrazit všechny příkazy |

## Řešení problémů

- **Instalace selže:** ověř, že sandbox i CS2 jsou na stejném disku NTFS.
- **Boti nereagují:** ověř, že je v sandboxu nainstalovaný CS2-Bot-Improver. HumanBots bez `BotControllerApi` nefunguje.
- **Před online hraním:** offline hru úplně zavři a spusť CS2 normálně přes Steam.

## Další informace (English)

- [Launcher a příkazy v chatu](../LAUNCHER.md)
- [Osobnosti](../PERSONALITIES.md)
- [Měření](../RANK_BENCHMARKS.md)
- [Vlastní mapy](../CUSTOM_MAPS.md)
- [Dedikovaný server](../../README.md#dedicated-server-admin)

Našel se překlep nebo chyba v překladu? Založ issue nebo pull request.
