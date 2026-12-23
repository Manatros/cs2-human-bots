**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · **Türkçe** · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: İnsan gibi oynayan, ranka göre ayarlanmış CS2 botları

Gerçek Premier ve Rekabetçi demolarına göre ayarlanmış Counter-Strike 2 botları: 13 rank seviyesi, 19 kişilik, karışık ranklı takımlar ve Steam klasöründen ayrı bir çevrimdışı kurulum.

*Bu kısa sürümdür. Eksiksiz kaynak [İngilizce README](../../README.md) dosyasıdır.*

> **Yalnızca çevrimdışı oynayın.** Resmî olmayan bir topluluk projesidir, Valve tarafından onaylanmamıştır; kullanım riski size aittir. Modu **asla** gerçek Steam klasörünüze kurmayın ve VAC korumalı sunucularda ya da FACEIT gibi platformlarda **asla** kullanmayın. Kurulum aracı ayrı bir kopya oluşturur, launcher oyunu her zaman `-insecure +sv_lan 1` ile başlatır. Önce [SECURITY_VAC.md](../../SECURITY_VAC.md) dosyasını okuyun.

## Botlar neler yapabiliyor?

- **Gerçek demolara göre ayarlı:** headshot oranı, raunt başına bomba sayısı, bomba hasarı, düello mesafesi ve trade oranı insan maçlarıyla karşılaştırılır.
- **19 kişilik:** beş rolde agresif, dengeli ve savunmacı oyuncular ile tipik SoloQ karakterleri. `personalities.json` dosyasından düzenlenebilir.
- **Karışık takımlar:** gerçek bir arkadaş grubu gibi, aynı takımda 5k ile 25k arası oyuncular.
- **İnsana benzer kararlar:** fake, clutch, eko raundu, silah bırakma ve ranka uygun hatalar.
- **Sohbet veya ping ile komut:** konsolu açmadan takım arkadaşlarınıza nereye gideceklerini söyleyin.
- **Özel haritalar:** Atölye haritalarını veya kendi haritalarınızı botlarla test edin.

## Hızlı başlangıç (Windows)

1. [Sürüm ZIP dosyasını](https://github.com/Manatros/cs2-human-bots/releases) ve [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) paketini indirip açın.
2. `launcher\Launch-HumanBots.bat` dosyasını çalıştırın (v1.3.0 ve sonrası) ve sandbox’ı kurun. Yaklaşık 500 MB yer kaplar ve CS2 ile aynı NTFS sürücüsünde olmalıdır.
3. Harita ve hazır ayar seçip çevrimdışı oyunu başlatın.

Launcher kullanmadan, açtığınız klasörde PowerShell ile:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Ranklar ve hazır ayarlar

| Grup | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Rekabetçi** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Profesyonel** | `pro` |
| **Hazır ayarlar** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Oyun içi sohbet komutları (v1.3.0 ve sonrası)

| Komut | Etki |
|---|---|
| `!a` `!b` `!mid` | A, B veya ortaya saldır |
| `!fake a` `!fake b` `!split a` `!split b` | Bir bölgeye fake at ya da ortadan bölün |
| `!eco` `!force` `!save` | Eko, force buy veya silahı saklama |
| `!drop` | Takım arkadaşından silah iste |
| `!auto` | Kararı yeniden botlara bırak |
| `!rank p15k` | Rankı değiştir (yalnızca host/yönetici) |
| `!preset friendgroup` | Hazır ayar yükle (yalnızca host/yönetici) |
| `!bots` | Tüm komutları göster |

## Sorun giderme

- **Kurulum başarısız oluyor:** sandbox ile CS2’nin aynı NTFS sürücüsünde olduğunu kontrol edin.
- **Botlar tepki vermiyor:** CS2-Bot-Improver’ın sandbox’a kurulu olduğunu kontrol edin. HumanBots, `BotControllerApi` olmadan çalışmaz.
- **Çevrimiçi oynamadan önce:** çevrimdışı oyunu tamamen kapatın ve CS2’yi Steam üzerinden normal şekilde başlatın.

## Daha fazla bilgi (English)

- [Launcher ve sohbet komutları](../LAUNCHER.md)
- [Kişilikler](../PERSONALITIES.md)
- [Ölçümler](../RANK_BENCHMARKS.md)
- [Özel haritalar](../CUSTOM_MAPS.md)
- [Özel sunucu (dedicated)](../../README.md#dedicated-server-admin)

Çeviri hatası mı buldunuz? Issue veya pull request açabilirsiniz.
