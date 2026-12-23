**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · **한국어** · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: 사람처럼 플레이하는 랭크별 CS2 봇

실제 프리미어 및 경쟁전 데모를 기준으로 조정한 Counter-Strike 2 봇입니다. 13개 랭크 단계, 19가지 성격, 랭크 혼합 팀을 지원하며 Steam 폴더와 분리된 오프라인 환경에 설치됩니다.

*요약본입니다. 전체 내용은 [영문 README](../../README.md)를 참고하세요.*

> **오프라인 전용입니다.** Valve의 승인을 받지 않은 비공식 커뮤니티 프로젝트이며, 사용에 따른 책임은 본인에게 있습니다. 실제 Steam 폴더에는 **절대** 설치하지 말고, VAC 보안 서버나 FACEIT 같은 플랫폼에서도 **절대** 사용하지 마세요. 설치 프로그램은 분리된 사본을 만들고, 런처는 항상 `-insecure +sv_lan 1`로 실행합니다. 먼저 [SECURITY_VAC.md](../../SECURITY_VAC.md)를 읽어 주세요.

## 봇의 특징

- **실제 데모 기준 조정:** 헤드샷 비율, 라운드당 투척 무기 수, 투척 무기 피해량, 교전 거리, 트레이드 비율을 사람의 경기와 비교합니다.
- **19가지 성격:** 다섯 역할마다 공격형, 중립형, 수비형이 있고 솔로 큐에서 흔히 보는 유형도 있습니다. `personalities.json`에서 수정할 수 있습니다.
- **랭크 혼합 팀:** 실제 친구들끼리 모인 팀처럼 5k부터 25k까지 한 팀에 넣을 수 있습니다.
- **사람 같은 판단:** 페이크, 클러치, 에코 라운드, 무기 드롭을 하고 랭크에 맞는 실수도 합니다.
- **채팅이나 핑으로 지시:** 콘솔을 열지 않고 팀원에게 갈 곳을 알려 줄 수 있습니다.
- **커스텀 맵 지원:** 창작마당 맵이나 직접 만든 맵을 봇으로 테스트할 수 있습니다.

## 빠른 시작(Windows)

1. [릴리스 ZIP](https://github.com/Manatros/cs2-human-bots/releases)과 [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver)를 내려받아 압축을 풉니다.
2. `launcher\Launch-HumanBots.bat`(v1.3.0 이상)을 실행해 샌드박스를 설정합니다. 약 500MB가 필요하며 CS2와 같은 NTFS 드라이브에 있어야 합니다.
3. 맵과 프리셋을 고른 뒤 오프라인 게임을 시작합니다.

런처 없이 사용하려면 압축을 푼 폴더에서 PowerShell을 실행하세요.

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## 랭크와 프리셋

| 그룹 | ID |
|---|---|
| **프리미어** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **경쟁전** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **프로** | `pro` |
| **프리셋** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## 게임 내 채팅 명령어(v1.3.0 이상)

| 명령어 | 효과 |
|---|---|
| `!a` `!b` `!mid` | A, B 또는 미드 공격 |
| `!fake a` `!fake b` `!split a` `!split b` | 한쪽 사이트 페이크 또는 미드를 통한 스플릿 |
| `!eco` `!force` `!save` | 에코, 포스 바이 또는 무기 보존 |
| `!drop` | 팀원에게 무기 요청 |
| `!auto` | 봇이 다시 스스로 판단 |
| `!rank p15k` | 랭크 변경(호스트/관리자 전용) |
| `!preset friendgroup` | 프리셋 불러오기(호스트/관리자 전용) |
| `!bots` | 모든 명령어 표시 |

## 문제 해결

- **설치에 실패할 때:** 샌드박스와 CS2가 같은 NTFS 드라이브에 있는지 확인하세요.
- **봇이 반응하지 않을 때:** 샌드박스에 CS2-Bot-Improver가 설치되어 있는지 확인하세요. `BotControllerApi`가 없으면 HumanBots가 작동하지 않습니다.
- **온라인 플레이 전:** 오프라인 게임을 완전히 종료하고 Steam에서 평소처럼 CS2를 실행하세요.

## 자세한 정보 (English)

- [런처와 채팅 명령어](../LAUNCHER.md)
- [성격](../PERSONALITIES.md)
- [측정 결과](../RANK_BENCHMARKS.md)
- [커스텀 맵](../CUSTOM_MAPS.md)
- [전용 서버](../../README.md#dedicated-server-admin)

번역 오류를 발견하셨다면 issue나 pull request를 남겨 주세요.
