**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · **Bahasa Indonesia** · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Bot CS2 yang bermain seperti manusia, disesuaikan per rank

Bot untuk Counter-Strike 2 yang disetel berdasarkan demo asli Premier dan Competitive: 13 tingkat rank, 19 kepribadian, tim dengan rank campuran, dan instalasi offline yang terpisah dari folder Steam.

*Ini versi ringkas. Acuan lengkapnya adalah [README bahasa Inggris](../../README.md).*

> **Khusus untuk bermain offline.** Proyek komunitas tidak resmi dan tidak disetujui Valve; risiko ditanggung sendiri. **Jangan pernah** memasang mod ini di folder Steam asli atau memakainya di server yang dilindungi VAC maupun platform seperti FACEIT. Installer membuat salinan terpisah, dan launcher selalu menjalankan game dengan `-insecure +sv_lan 1`. Baca [SECURITY_VAC.md](../../SECURITY_VAC.md) terlebih dahulu.

## Kemampuan bot

- **Disetel dengan demo asli:** persentase headshot, granat per ronde, damage utility, jarak duel, dan trade dibandingkan dengan pertandingan manusia.
- **19 kepribadian:** pemain agresif, netral, dan defensif dalam lima peran, ditambah tipe khas SoloQ. Bisa diubah di `personalities.json`.
- **Tim campuran:** pemain 5k sampai 25k dalam satu tim, seperti kelompok teman sungguhan.
- **Keputusan ala manusia:** fake, clutch, ronde eco, memberi senjata, dan kesalahan yang sesuai dengan rank.
- **Perintah lewat chat atau ping:** beri tahu rekan tim harus ke mana tanpa membuka konsol.
- **Map kustom:** uji map Workshop atau buatanmu sendiri bersama bot.

## Mulai cepat (Windows)

1. Unduh dan ekstrak [ZIP rilis](https://github.com/Manatros/cs2-human-bots/releases) serta [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Jalankan `launcher\Launch-HumanBots.bat` (mulai v1.3.0) dan siapkan sandbox. Ukurannya sekitar 500 MB dan harus berada di drive NTFS yang sama dengan CS2.
3. Pilih map dan preset, lalu mulai permainan offline.

Tanpa launcher, gunakan PowerShell dari folder hasil ekstrak:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Rank dan preset

| Grup | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Pro** | `pro` |
| **Preset** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Perintah di chat game (mulai v1.3.0)

| Perintah | Efek |
|---|---|
| `!a` `!b` `!mid` | Serang A, B, atau mid |
| `!fake a` `!fake b` `!split a` `!split b` | Fake ke satu site atau split lewat mid |
| `!eco` `!force` `!save` | Eco, force buy, atau simpan senjata |
| `!drop` | Minta senjata dari rekan tim |
| `!auto` | Bot kembali mengambil keputusan sendiri |
| `!rank p15k` | Ubah rank (khusus host/admin) |
| `!preset friendgroup` | Muat preset (khusus host/admin) |
| `!bots` | Tampilkan semua perintah |

## Mengatasi masalah

- **Instalasi gagal:** pastikan sandbox dan CS2 berada di drive NTFS yang sama.
- **Bot tidak merespons:** pastikan CS2-Bot-Improver terpasang di sandbox. HumanBots tidak berjalan tanpa `BotControllerApi`.
- **Sebelum bermain online:** tutup game offline sepenuhnya, lalu jalankan CS2 seperti biasa lewat Steam.

## Informasi lebih lanjut (English)

- [Launcher dan perintah chat](../LAUNCHER.md)
- [Kepribadian](../PERSONALITIES.md)
- [Hasil pengukuran](../RANK_BENCHMARKS.md)
- [Map kustom](../CUSTOM_MAPS.md)
- [Server dedicated](../../README.md#dedicated-server-admin)

Menemukan kesalahan terjemahan? Silakan buka issue atau pull request.
