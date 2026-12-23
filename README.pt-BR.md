# CS2 HumanBots — Bots de CS2 Realistas e Calibrados por Patente

**Language:** [English](README.md) · [简体中文](README.zh-CN.md) · [Русский](README.ru.md) · **Português (BR)** · [Deutsch](docs/i18n/README.de.md) · [Español](docs/i18n/README.es.md) · [Français](docs/i18n/README.fr.md) · [Italiano](docs/i18n/README.it.md) · [Polski](docs/i18n/README.pl.md) · [Čeština](docs/i18n/README.cs.md) · [Українська](docs/i18n/README.uk.md) · [Türkçe](docs/i18n/README.tr.md) · [العربية](docs/i18n/README.ar.md) · [日本語](docs/i18n/README.ja.md) · [한국어](docs/i18n/README.ko.md) · [Bahasa Indonesia](docs/i18n/README.id.md) · [Tiếng Việt](docs/i18n/README.vi.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![CS2](https://img.shields.io/badge/Game-Counter--Strike%202-orange.svg)](https://www.counter-strike.net/)
[![Offline Only](https://img.shields.io/badge/Mode-Offline%20Only%20(-insecure)-brightgreen.svg)](SECURITY_VAC.md)

Plugin CounterStrikeSharp para Counter-Strike 2 com bots calibrados a partir de demos reais (`.dem`): **13 níveis de patente** (Premier 5k–25k, Competitivo Prata II até Global Elite, Tier-1 Pro), **19 personalidades em JSON**, **times mistos com 5 patentes diferentes**, fakes e clutches realistas, **ordens por ping/chat**, **Launcher gráfico para Windows** e **sandbox offline isolada por hardlinks (proteção VAC)**.

> **Segurança VAC:** Projeto comunitário não oficial, sem vínculo com a Valve. O instalador cria uma sandbox isolada fora da pasta da Steam e sempre inicia com `-insecure +sv_lan 1`. **Nunca** instale mods na sua pasta original da Steam nem jogue em servidores protegidos por VAC ou plataformas como FACEIT/Gamers Club. Leia [SECURITY_VAC.md](SECURITY_VAC.md) antes de instalar.

---

## Principais Recursos (v1.3.0)

- **Calibração humana real (sem "aimbot robótico"):** Taxa de HS%, granadas por round, dano de utilitário, distância de duelo e economia ajustados contra demos reais (com filtro anti-cheater). Ajuste por patente de velocidade de rotação da mira e campo de visão (`nav_smooth_spring_yaw_rotation_speed`, `bot_max_vision_distance_override`, `nav_potentially_visible_dot_tolerance`) elimina giros instantâneos de 180°.
- **19 personalidades em `personalities.json`:** 5 funções (`entry`, `awper`, `rifler`, `lurker`, `support`) × 3 estilos + 4 arquétipos de fila solo (*SoloQ Hero*, *K/D Baiter*, *Perma-Forcer*, *IGL Captain*), mantidos na troca de lados.
- **Cadência por arma e economia observável justa:** Rajadas calibradas separadamente para AK-47, M4A4 e M4A1-S; CTs decidem colete sem capacete apenas com dados observáveis (placar, bônus de derrota MR12 e rifles TR vistos/ouvidos) — sem ler o dinheiro escondido do inimigo.
- **Ordens de aliados sem console:** Use pings nativos de Bomb A/B, rádio ou comandos no chat (`!a`, `!b`, `!mid`, `!fake a`, `!split b`, `!eco`, `!force`, `!save`, `!drop`, `!auto`, `!rank p15k`, `!preset friendgroup`). Eventos reais do jogo (C4 plantada ou dropada) sempre têm prioridade sobre pings antigos.
- **Launcher Windows sem dependências:** Clique duas vezes em `launcher\Launch-HumanBots.bat` para checar o status de segurança VAC, escolher mapa (incluindo mapas customizados `.vpk`), selecionar presets prontos e ajustar o slider de sensibilidade da mira.
- **IGL opcional com LLM local (Ollama):** Funciona 100% em C# por padrão (sem Python/GPU); usuários avançados podem ativar `tools/llm_igl/igl_bridge.py` para chamadas táticas via Ollama local.

---

## Início Rápido (Windows Offline)

1. Baixe o [Release ZIP](https://github.com/Manatros/cs2-human-bots/releases) e o pacote base [ed0ard/CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) (`BotControllerApi` e `NadeSystem`).
2. Execute **`launcher\Launch-HumanBots.bat`**, selecione **Português** e clique em **Configurar / Reparar Sandbox**.
3. Verifique o selo verde **Sandbox VAC Segura**, escolha o mapa e o preset, e clique em **Jogar Offline com Segurança (-insecure)**.

Documentação completa e benchmarks: [README.md](README.md) · [docs/LAUNCHER.md](docs/LAUNCHER.md) · [docs/RANK_BENCHMARKS.md](docs/RANK_BENCHMARKS.md) · [docs/LLM_IGL.md](docs/LLM_IGL.md).
