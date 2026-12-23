**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · **Deutsch** · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Menschlich spielende CS2-Bots, nach Rang kalibriert

Bots für Counter-Strike 2, deren Verhalten an echten Premier- und Wettkampf-Demos gemessen wurde: 13 Rangstufen, 19 Persönlichkeiten, gemischte 5er-Teams und eine vom Steam-Ordner getrennte Offline-Installation.

*Kurzfassung. Maßgeblich und vollständig ist die [englische README](../../README.md).*

> **Nur offline spielen.** Inoffizielles Community-Projekt, nicht von Valve genehmigt, Nutzung auf eigenes Risiko. Installiere die Mod **nie** in deinen echten Steam-Ordner und nutze sie **nie** auf VAC-gesicherten Servern oder Plattformen wie FACEIT. Der Installer legt eine getrennte Kopie an, der Launcher startet immer mit `-insecure +sv_lan 1`. Lies vorher [SECURITY_VAC.md](../../SECURITY_VAC.md).

## Was die Bots können

- **An echten Demos kalibriert:** Headshot-Quote, Granaten pro Runde, Utility-Schaden, Duelldistanz und Trades werden mit menschlichen Matches verglichen.
- **19 Persönlichkeiten:** aggressive, neutrale und defensive Spieler in fünf Rollen, dazu SoloQ-Typen. Anpassbar in `personalities.json`.
- **Gemischte Teams:** Spieler von 5k bis 25k in einem Team, wie in einer echten Freundesgruppe.
- **Menschliche Entscheidungen:** Fakes, Clutches, Eco-Runden, Waffen-Drops und Fehler passend zum Rang.
- **Befehle per Chat oder Ping:** Du sagst deinen Mitspielern, wohin es geht, ganz ohne Konsole.
- **Auch für eigene Maps:** Workshop- und selbst gebaute Maps lassen sich mit Bots testen.

## Schnellstart (Windows)

1. Lade das [Release-ZIP](https://github.com/Manatros/cs2-human-bots/releases) und [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) herunter und entpacke beide.
2. Starte `launcher\Launch-HumanBots.bat` (ab v1.3.0) und richte die Sandbox ein. Sie braucht rund 500 MB und muss auf demselben NTFS-Laufwerk wie CS2 liegen.
3. Wähle Map und Preset und starte das Offline-Spiel.

Ohne Launcher geht es in PowerShell, ausgeführt im entpackten Ordner:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Ränge und Presets

| Gruppe | IDs |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Wettkampf** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Profi** | `pro` |
| **Presets** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Befehle im Spielchat (ab v1.3.0)

| Befehl | Wirkung |
|---|---|
| `!a` `!b` `!mid` | A, B oder Mitte angreifen |
| `!fake a` `!fake b` `!split a` `!split b` | Einen Spot antäuschen oder über die Mitte aufteilen |
| `!eco` `!force` `!save` | Sparen, Force-Buy oder Waffen behalten |
| `!drop` | Einen Mitspieler um eine Waffe bitten |
| `!auto` | Bots entscheiden wieder selbst |
| `!rank p15k` | Rang ändern (nur Host/Admin) |
| `!preset friendgroup` | Preset laden (nur Host/Admin) |
| `!bots` | Alle Befehle anzeigen |

## Hilfe bei Problemen

- **Installation schlägt fehl:** Prüfe, ob Sandbox und CS2 auf demselben NTFS-Laufwerk liegen.
- **Bots reagieren nicht:** Prüfe, ob CS2-Bot-Improver in der Sandbox installiert ist. Ohne `BotControllerApi` läuft HumanBots nicht.
- **Vor dem Online-Spielen:** Schließe das Offline-Spiel ganz und starte CS2 normal über Steam.

## Mehr dazu (English)

- [Launcher und Chatbefehle](../LAUNCHER.md)
- [Persönlichkeiten](../PERSONALITIES.md)
- [Messwerte](../RANK_BENCHMARKS.md)
- [Eigene Maps](../CUSTOM_MAPS.md)
- [Dedizierter Server](../../README.md#dedicated-server-admin)

Übersetzungsfehler gefunden? Ein Issue oder Pull Request ist willkommen.
