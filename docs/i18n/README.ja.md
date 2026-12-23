**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · **日本語** · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: 人間らしく動く、ランク別に調整された CS2 ボット

Premier と競技モードの実際のデモを基に調整した Counter-Strike 2 用ボットです。13 段階のランク、19 種類の性格、ランク混合チームに対応し、Steam フォルダーとは別の場所にオフライン環境を作成します。

*これは短縮版です。完全な情報は[英語版 README](../../README.md) をご覧ください。*

> **オフライン専用です。** Valve の承認を受けていない非公式のコミュニティプロジェクトです。自己責任でご利用ください。実際の Steam フォルダーには**絶対に**インストールせず、VAC 保護サーバーや FACEIT などのプラットフォームでは**絶対に**使用しないでください。インストーラーは独立したコピーを作成し、ランチャーは常に `-insecure +sv_lan 1` を付けて起動します。先に [SECURITY_VAC.md](../../SECURITY_VAC.md) をお読みください。

## ボットの特徴

- **実際のデモで調整：** ヘッドショット率、ラウンドごとのグレネード数、グレネードのダメージ、撃ち合いの距離、トレード率を人間の試合と比較しています。
- **19 種類の性格：** 5 つの役割それぞれに攻撃型、中立型、守備型があり、SoloQ でよく見るタイプも加わります。`personalities.json` で編集できます。
- **ランク混合チーム：** 実際の友人グループのように、5k から 25k までのプレイヤーを同じチームに入れられます。
- **人間らしい判断：** フェイク、クラッチ、エコラウンド、武器のドロップ、ランク相応のミスをします。
- **チャットや ping で指示：** コンソールを開かずに、味方へ行き先を伝えられます。
- **カスタムマップ対応：** ワークショップのマップや自作マップをボットでテストできます。

## クイックスタート（Windows）

1. [リリース ZIP](https://github.com/Manatros/cs2-human-bots/releases) と [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) をダウンロードして展開します。
2. `launcher\Launch-HumanBots.bat`（v1.3.0 以降）を起動し、サンドボックスを設定します。約 500 MB の空き容量が必要で、CS2 と同じ NTFS ドライブに置く必要があります。
3. マップとプリセットを選び、オフラインでゲームを開始します。

ランチャーを使わない場合は、展開したフォルダーで PowerShell を実行します。

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## ランクとプリセット

| グループ | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **競技** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **プロ** | `pro` |
| **プリセット** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## ゲーム内チャットのコマンド（v1.3.0 以降）

| コマンド | 効果 |
|---|---|
| `!a` `!b` `!mid` | A、B、またはミッドを攻める |
| `!fake a` `!fake b` `!split a` `!split b` | 片方のサイトへのフェイク、またはミッド経由のスプリット |
| `!eco` `!force` `!save` | エコ、フォースバイ、または武器の温存 |
| `!drop` | 味方に武器を頼む |
| `!auto` | 判断をボットに戻す |
| `!rank p15k` | ランクを変更（ホスト／管理者のみ） |
| `!preset friendgroup` | プリセットを読み込む（ホスト／管理者のみ） |
| `!bots` | すべてのコマンドを表示 |

## トラブルシューティング

- **インストールに失敗する：** サンドボックスと CS2 が同じ NTFS ドライブにあるか確認してください。
- **ボットが反応しない：** サンドボックスに CS2-Bot-Improver が入っているか確認してください。`BotControllerApi` がないと HumanBots は動作しません。
- **オンラインで遊ぶ前に：** オフライン版を完全に終了し、Steam から通常どおり CS2 を起動してください。

## 詳しい情報 (English)

- [ランチャーとチャットコマンド](../LAUNCHER.md)
- [性格](../PERSONALITIES.md)
- [測定結果](../RANK_BENCHMARKS.md)
- [カスタムマップ](../CUSTOM_MAPS.md)
- [専用サーバー](../../README.md#dedicated-server-admin)

翻訳の誤りを見つけた場合は、issue または pull request でお知らせください。
