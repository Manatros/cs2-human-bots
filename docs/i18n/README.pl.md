**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · **Polski** · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Boty do CS2, które grają jak ludzie, dopasowane do rangi

Boty do Counter-Strike 2 dostrojone na podstawie prawdziwych dem z trybów Premier i turniejowego: 13 poziomów rang, 19 osobowości, drużyny o mieszanych rangach i instalacja offline oddzielona od folderu Steam.

*Wersja skrócona. Pełnym źródłem jest [README po angielsku](../../README.md).*

> **Tylko do gry offline.** Nieoficjalny projekt społeczności, niezatwierdzony przez Valve. Używasz na własne ryzyko. **Nigdy** nie instaluj moda w prawdziwym folderze Steam i **nigdy** nie używaj go na serwerach chronionych przez VAC ani na platformach takich jak FACEIT. Instalator tworzy oddzielną kopię, a launcher zawsze uruchamia grę z `-insecure +sv_lan 1`. Najpierw przeczytaj [SECURITY_VAC.md](../../SECURITY_VAC.md).

## Co potrafią boty

- **Kalibracja na prawdziwych demach:** odsetek headshotów, granaty na rundę, obrażenia od granatów, dystans pojedynków i trade’y są porównywane z meczami ludzi.
- **19 osobowości:** gracze agresywni, neutralni i defensywni w pięciu rolach oraz typowe postacie z SoloQ. Można je edytować w `personalities.json`.
- **Mieszane drużyny:** gracze od 5k do 25k w jednym zespole, jak w prawdziwej grupie znajomych.
- **Ludzkie decyzje:** fake’i, clutche, rundy eco, oddawanie broni i błędy odpowiednie do rangi.
- **Polecenia przez czat lub ping:** powiedz botom z drużyny, dokąd iść, bez otwierania konsoli.
- **Własne mapy:** testuj z botami mapy z Warsztatu albo własnego autorstwa.

## Szybki start (Windows)

1. Pobierz i rozpakuj [ZIP z wydaniem](https://github.com/Manatros/cs2-human-bots/releases) oraz [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Uruchom `launcher\Launch-HumanBots.bat` (od v1.3.0) i skonfiguruj sandbox. Zajmuje około 500 MB i musi być na tym samym dysku NTFS co CS2.
3. Wybierz mapę i preset, a potem uruchom grę offline.

Bez launchera użyj PowerShell w rozpakowanym folderze:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Rangi i presety

| Grupa | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Turniejowy** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Pro** | `pro` |
| **Presety** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Komendy na czacie w grze (od v1.3.0)

| Komenda | Działanie |
|---|---|
| `!a` `!b` `!mid` | Atak na A, B lub mid |
| `!fake a` `!fake b` `!split a` `!split b` | Fake na jeden bombsite albo split przez mid |
| `!eco` `!force` `!save` | Eco, force buy lub zachowanie broni |
| `!drop` | Prośba o broń od członka drużyny |
| `!auto` | Boty znów decydują same |
| `!rank p15k` | Zmiana rangi (tylko host/admin) |
| `!preset friendgroup` | Wczytanie presetu (tylko host/admin) |
| `!bots` | Lista wszystkich komend |

## Rozwiązywanie problemów

- **Instalacja się nie udaje:** sprawdź, czy sandbox i CS2 są na tym samym dysku NTFS.
- **Boty nie reagują:** sprawdź, czy CS2-Bot-Improver jest zainstalowany w sandboxie. HumanBots nie działa bez `BotControllerApi`.
- **Przed grą online:** całkowicie zamknij grę offline i uruchom CS2 normalnie przez Steam.

## Więcej informacji (English)

- [Launcher i komendy czatu](../LAUNCHER.md)
- [Osobowości](../PERSONALITIES.md)
- [Pomiary](../RANK_BENCHMARKS.md)
- [Własne mapy](../CUSTOM_MAPS.md)
- [Serwer dedykowany](../../README.md#dedicated-server-admin)

Widzisz błąd w tłumaczeniu? Zgłoś issue lub pull request.
