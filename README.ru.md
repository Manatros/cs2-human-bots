# CS2 HumanBots — Реалистичные боты CS2, откалиброванные по реальным демкам

**Language:** [English](README.md) · [简体中文](README.zh-CN.md) · **Русский** · [Português (BR)](README.pt-BR.md) · [Deutsch](docs/i18n/README.de.md) · [Español](docs/i18n/README.es.md) · [Français](docs/i18n/README.fr.md) · [Italiano](docs/i18n/README.it.md) · [Polski](docs/i18n/README.pl.md) · [Čeština](docs/i18n/README.cs.md) · [Українська](docs/i18n/README.uk.md) · [Türkçe](docs/i18n/README.tr.md) · [العربية](docs/i18n/README.ar.md) · [日本語](docs/i18n/README.ja.md) · [한국어](docs/i18n/README.ko.md) · [Bahasa Indonesia](docs/i18n/README.id.md) · [Tiếng Việt](docs/i18n/README.vi.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![CS2](https://img.shields.io/badge/Game-Counter--Strike%202-orange.svg)](https://www.counter-strike.net/)
[![Offline Only](https://img.shields.io/badge/Mode-Offline%20Only%20(-insecure)-brightgreen.svg)](SECURITY_VAC.md)

Плагин для Counter-Strike 2 на базе CounterStrikeSharp, делающий ботов похожими на реальных игроков: **13 откалиброванных рангов** (Premier 5k–25k, Competitive Silver II – Global Elite, Tier-1 Pro), **19 настраиваемых JSON-характеров**, **смешанные стаки из 5 разных рангов**, реалистичные фейки и клатчи, **голосовые и чат-команды от игрока**, **Windows-лаунчер без консоли** и **VAC-изолированная офлайн-песочница на жёстких ссылках**.

> **Безопасность VAC:** Неофициальный проект сообщества, не связанный с Valve. Установщик создаёт изолированную копию CS2 вне папки Steam и всегда запускает её с `-insecure +sv_lan 1`. **Никогда** не устанавливайте моды в основную папку Steam и не используйте их на серверах с VAC или FACEIT. Подробности: [SECURITY_VAC.md](SECURITY_VAC.md).

---

## Что нового и чем отличается от базового CS2-Bot-Improver (v1.3.0)

- **Калибровка по реальным `.dem`-матчам (без «аимбота»):** Процент хэдшотов, гранаты за раунд, урон гранатами, дистанция дуэлей и экономика сверены с реальными демками (с фильтром против читеров). Поранговая настройка пружины поворота и обзора (`nav_smooth_spring_yaw_rotation_speed`, `bot_max_vision_distance_override`, `nav_potentially_visible_dot_tolerance`) убирает роботизированные развороты на 180°.
- **19 характеров (`personalities.json`):** 5 ролей (`entry`, `awper`, `rifler`, `lurker`, `support`) × 3 стиля + 4 типажа соло-очереди (*SoloQ Hero*, *K/D Baiter*, *Perma-Forcer*, *IGL Captain*). Характер и ранг сохраняются после смены сторон.
- **Честная наблюдаемая экономика и ритм стрельбы:** Индивидуальный цикл очередей для AK-47, M4A4 и M4A1-S; решение CT о покупке шлема строится только на наблюдаемых данных (итоги раундов, бонус за серию поражений MR12, увиденные/услышанные винтовки T) без «подглядывания» в скрытый баланс врага.
- **Команды живого игрока (пинги, радио и чат):** Поддержка стандартных пингов на плент A/B, радиокоманд и быстрых команд в чате (`!a`, `!b`, `!mid`, `!fake a`, `!split b`, `!eco`, `!force`, `!save`, `!drop`, `!auto`, `!rank p15k`, `!preset friendgroup`). Факты движка (установка или потеря C4) всегда важнее старых пингов.
- **Windows GUI-лаунчер без зависимостей:** Двойной клик по `launcher\Launch-HumanBots.bat` — зелёный индикатор чистоты Steam/VAC, выбор карты (включая кастомные `.vpk`), готовые пресеты, ползунок мягкости аима и выбор языка интерфейса (EN / ZH / RU / PT-BR).
- **Опциональный локальный LLM-капитан (Ollama IGL):** По умолчанию плагин на 100% работает на быстром C# без Python и видеокарты; при желании можно подключить `tools/llm_igl/igl_bridge.py` к локальной Ollama для тактического IGL-управления в фризтайме и мид-раунде.

---

## Поддерживаемые ранги и пресеты

| Группа | Команды / ID |
|---|---|
| **Premier (шаг 5k)** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive** | `c_s2` (Silver II), `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` (Global Elite) |
| **Про-уровень** | `pro` |
| **Быстрые пресеты (`!preset`)** | `friendgroup` (5k–25k), `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

---

## Быстрый старт (Windows офлайн)

1. Скачайте [Release ZIP](https://github.com/Manatros/cs2-human-bots/releases) и базовый пакет [ed0ard/CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) (даёт `BotControllerApi` и `NadeSystem`).
2. Запустите **`launcher\Launch-HumanBots.bat`**, выберите язык **Русский** и нажмите **«Установить / починить песочницу»**.
3. Убедитесь, что индикатор **VAC-песочницы** зелёный, выберите карту и пресет и нажмите **«Играть офлайн (-insecure)»**.

Подробная документация, замеры калибровки и настройка кастомных карт: [README.md](README.md) · [docs/LAUNCHER.md](docs/LAUNCHER.md) · [docs/RANK_BENCHMARKS.md](docs/RANK_BENCHMARKS.md) · [docs/LLM_IGL.md](docs/LLM_IGL.md).
