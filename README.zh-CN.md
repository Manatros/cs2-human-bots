# CS2 HumanBots — 基于真实录像标定的拟人化 CS2 段位人机

**Language:** [English](README.md) · **简体中文** · [Русский](README.ru.md) · [Português (BR)](README.pt-BR.md) · [Deutsch](docs/i18n/README.de.md) · [Español](docs/i18n/README.es.md) · [Français](docs/i18n/README.fr.md) · [Italiano](docs/i18n/README.it.md) · [Polski](docs/i18n/README.pl.md) · [Čeština](docs/i18n/README.cs.md) · [Українська](docs/i18n/README.uk.md) · [Türkçe](docs/i18n/README.tr.md) · [العربية](docs/i18n/README.ar.md) · [日本語](docs/i18n/README.ja.md) · [한국어](docs/i18n/README.ko.md) · [Bahasa Indonesia](docs/i18n/README.id.md) · [Tiếng Việt](docs/i18n/README.vi.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![CS2](https://img.shields.io/badge/Game-Counter--Strike%202-orange.svg)](https://www.counter-strike.net/)
[![Offline Only](https://img.shields.io/badge/Mode-Offline%20Only%20(-insecure)-brightgreen.svg)](SECURITY_VAC.md)

基于真实 CS2 优先模式（Premier）和竞技模式录像（`.dem`）标定的拟人化人机插件——提供 **13 个段位档位**、**19 种可扩展 JSON 玩家性格**、**混合段位五黑车队**、**真实残局与假动作心理博弈**、**局内聊天/标记指挥**、**免控制台 Windows 图形启动器**，以及**独立硬链接离线沙盒（不修改原版 Steam CS2 文件）**。

> **离线安全声明：** 本项目为非官方社区开源工具，与 Valve 无关。Windows 启动器通过硬链接在 Steam 目录外建立完全隔离的离线沙盒，并强制启用 `-insecure +sv_lan 1`。**严禁**用于任何 VAC 保护服务器或第三方对战平台（如完美世界、5E、FACEIT）。正常联机请直接从 Steam 启动原版 CS2。安装前请务必阅读 [SECURITY_VAC.md](SECURITY_VAC.md)。

---

## 核心特色（v1.3.0）

- **告别“锁头外挂感”，还原真实人类段位：** 对照真实 CS2 对局录像（剔除明显暴力作弊局）标定爆头率、每回合道具数、道具伤害、对枪距离与经济纪律，并通过段位分级引擎转向弹簧与视野参数（`nav_smooth_spring_yaw_rotation_speed`、`bot_max_vision_distance_override`、`nav_potentially_visible_dot_tolerance`）消除机械 180° 瞬秒。
- **19 种真实玩家性格（`personalities.json`）：** 覆盖 5 大位置（突破、狙击、步枪、自由人、辅助）× 激进/均衡/保守，外加 4 种真实单排人格（单排战神、保 K/D 卖队友型、每局必强起型、指挥队长），半场换边保持身份不重置。
- **混合段位五黑模拟：** 同一队可自由混搭不同段位（例如 `!preset friendgroup` 模拟 5k/10k/15k/20k/25k 朋友开黑车队）。
- **心理博弈、武器连射节奏与真实经济推演：** 假下包骗拉、假拆包与按 C4 倒计时强制强拆、假换弹骗身位、静步放人（Trigger Discipline）、AK/M4A4/M4A1-S 独立连射急停节奏、仅基于可观测信息（回合胜负、连败经济、击杀与枪声）判断 CT 是否买头盔。
- **免控制台局内指挥：** 支持原生游戏标记/无线电（标记 A/B 点）与团队聊天指令（`!a`、`!b`、`!mid`、`!fake a`、`!split b`、`!eco`、`!save`、`!drop`、`!auto`、`!rank p15k`、`!preset friendgroup`），真实局势（已下包/掉包）自动优先于旧指令。
- **零依赖 Windows 图形启动器：** 双击 `launcher\Launch-HumanBots.bat` 即可选择地图（自动识别沙盒内自定义地图）、一键切换预设、实时查看 VAC 沙盒安全状态、调节瞄准手感滑块，无需安装 Python/Node/Electron。
- **可选本地大模型指挥官（Ollama IGL）：** 默认 100% 纯 C# 零依赖运行；发烧友可选启用 `tools/llm_igl/igl_bridge.py` 接入本地 Ollama 进行冻结时间与回合中段战术指挥（绝不接管 64Hz 瞄准与移动）。

---

## 支持的段位与一键预设

| 类型 | 可用指令 ID |
|---|---|
| **优先模式 Premier（每 5k 一档）** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **竞技模式 Competitive（每 3 阶一档）** | `c_s2`（白银 II）, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge`（大地球） |
| **职业级 Tier-1 Pro** | `pro` |
| **一键预设（`!preset <名称>`）** | `friendgroup`（5k–25k 混排）, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

---

## 快速开始（Windows 离线玩家）

1. 下载 [Release ZIP](https://github.com/Manatros/cs2-human-bots/releases) 并解压，另需准备上游 [ed0ard/CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver)（提供底层 `BotControllerApi` 与 `NadeSystem`）。
2. 双击 **`launcher\Launch-HumanBots.bat`**，切换界面语言为 **简体中文**，点击 **“安装 / 修复沙盒”** 选择 `CS2-Bot-Improver` 目录和独立沙盒目录（需与 Steam 位于同一 NTFS 分区以支持硬链接）。
3. 确认顶部绿灯显示 **VAC 隔离沙盒安全**，选择地图与预设，点击 **“离线安全启动 (-insecure)”** 即可开玩。

完整说明、实测标定数据与自定义地图道具训练教程请见：[README.md](README.md) · [docs/LAUNCHER.md](docs/LAUNCHER.md) · [docs/RANK_BENCHMARKS.md](docs/RANK_BENCHMARKS.md) · [docs/LLM_IGL.md](docs/LLM_IGL.md)。
