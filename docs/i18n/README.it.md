**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · **Italiano** · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Bot per CS2 che giocano come persone, calibrati per grado

Bot per Counter-Strike 2 regolati su demo reali Premier e Competitive: 13 livelli di grado, 19 personalità, squadre di gradi misti e un’installazione offline separata dalla cartella di Steam.

*Versione breve. Il riferimento completo è il [README in inglese](../../README.md).*

> **Solo offline.** Progetto non ufficiale della community, non approvato da Valve: lo usi a tuo rischio. Non installare **mai** la mod nella vera cartella di Steam e non usarla **mai** su server protetti da VAC o piattaforme come FACEIT. L’installer crea una copia separata e il launcher si avvia sempre con `-insecure +sv_lan 1`. Leggi prima [SECURITY_VAC.md](../../SECURITY_VAC.md).

## Cosa sanno fare i bot

- **Calibrati su demo reali:** percentuale di headshot, granate per round, danni da utility, distanza dei duelli e trade vengono confrontati con partite umane.
- **19 personalità:** giocatori aggressivi, neutrali e difensivi in cinque ruoli, più profili tipici della SoloQ. Modificabili in `personalities.json`.
- **Squadre miste:** giocatori da 5k a 25k nella stessa squadra, come in un vero gruppo di amici.
- **Decisioni umane:** finte, clutch, round eco, armi passate ai compagni ed errori adeguati al grado.
- **Ordini via chat o ping:** indica ai compagni dove andare senza aprire la console.
- **Mappe personalizzate:** prova con i bot le mappe del Workshop o quelle create da te.

## Avvio rapido (Windows)

1. Scarica ed estrai lo [ZIP della release](https://github.com/Manatros/cs2-human-bots/releases) e [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Avvia `launcher\Launch-HumanBots.bat` (dalla v1.3.0) e configura la sandbox. Occupa circa 500 MB e deve trovarsi sulla stessa unità NTFS di CS2.
3. Scegli mappa e preset, poi avvia la partita offline.

Senza launcher, usa PowerShell dalla cartella estratta:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Gradi e preset

| Gruppo | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Pro** | `pro` |
| **Preset** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Comandi nella chat di gioco (dalla v1.3.0)

| Comando | Effetto |
|---|---|
| `!a` `!b` `!mid` | Attaccare A, B o il centro |
| `!fake a` `!fake b` `!split a` `!split b` | Fare una finta o dividersi passando dal centro |
| `!eco` `!force` `!save` | Risparmiare, forzare l’acquisto o conservare le armi |
| `!drop` | Chiedere un’arma a un compagno |
| `!auto` | I bot tornano a decidere da soli |
| `!rank p15k` | Cambiare grado (solo host/admin) |
| `!preset friendgroup` | Caricare un preset (solo host/admin) |
| `!bots` | Mostrare tutti i comandi |

## Risoluzione dei problemi

- **L’installazione non riesce:** verifica che la sandbox e CS2 siano sulla stessa unità NTFS.
- **I bot non rispondono:** verifica che CS2-Bot-Improver sia installato nella sandbox. HumanBots non funziona senza `BotControllerApi`.
- **Prima di giocare online:** chiudi del tutto il gioco offline e avvia CS2 normalmente da Steam.

## Approfondimenti (English)

- [Launcher e comandi in chat](../LAUNCHER.md)
- [Personalità](../PERSONALITIES.md)
- [Misurazioni](../RANK_BENCHMARKS.md)
- [Mappe personalizzate](../CUSTOM_MAPS.md)
- [Server dedicato](../../README.md#dedicated-server-admin)

Hai trovato un errore di traduzione? Apri una issue o una pull request.
