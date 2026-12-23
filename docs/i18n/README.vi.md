**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · **Tiếng Việt**

# CS2 HumanBots: Bot CS2 chơi giống người thật, tinh chỉnh theo bậc hạng

Bot cho Counter-Strike 2 được tinh chỉnh theo demo thật từ chế độ Premier và Competitive: 13 bậc hạng, 19 tính cách, đội hình nhiều bậc hạng và bản cài đặt ngoại tuyến tách biệt với thư mục Steam.

*Đây là bản rút gọn. Tài liệu đầy đủ là [README tiếng Anh](../../README.md).*

> **Chỉ dùng để chơi ngoại tuyến.** Đây là dự án cộng đồng không chính thức, không được Valve phê duyệt; bạn tự chịu rủi ro khi sử dụng. **Tuyệt đối không** cài mod vào thư mục Steam thật và **tuyệt đối không** dùng trên máy chủ có VAC hoặc nền tảng như FACEIT. Trình cài đặt tạo một bản sao riêng, còn launcher luôn khởi động với `-insecure +sv_lan 1`. Hãy đọc [SECURITY_VAC.md](../../SECURITY_VAC.md) trước.

## Bot có thể làm gì

- **Tinh chỉnh theo demo thật:** tỷ lệ headshot, số lựu đạn mỗi vòng, sát thương lựu đạn, khoảng cách đấu súng và tỷ lệ trade được so sánh với trận đấu của người thật.
- **19 tính cách:** người chơi tấn công, trung lập và phòng thủ ở năm vai trò, cùng các kiểu người thường gặp trong SoloQ. Có thể chỉnh trong `personalities.json`.
- **Đội hình hỗn hợp:** người chơi từ 5k đến 25k trong cùng một đội, như một nhóm bạn thật.
- **Quyết định giống người:** fake, clutch, vòng eco, thả súng cho đồng đội và mắc lỗi phù hợp với bậc hạng.
- **Ra lệnh bằng chat hoặc ping:** chỉ cho đồng đội nơi cần đến mà không cần mở console.
- **Bản đồ tùy chỉnh:** thử bản đồ Workshop hoặc bản đồ tự làm cùng với bot.

## Bắt đầu nhanh (Windows)

1. Tải và giải nén [tệp ZIP phát hành](https://github.com/Manatros/cs2-human-bots/releases) và [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Chạy `launcher\Launch-HumanBots.bat` (từ v1.3.0) và thiết lập sandbox. Sandbox cần khoảng 500 MB và phải nằm trên cùng ổ đĩa NTFS với CS2.
3. Chọn bản đồ và preset, rồi bắt đầu chơi ngoại tuyến.

Nếu không dùng launcher, hãy chạy PowerShell trong thư mục đã giải nén:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Bậc hạng và preset

| Nhóm | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Chuyên nghiệp** | `pro` |
| **Preset** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Lệnh trong khung chat của game (từ v1.3.0)

| Lệnh | Tác dụng |
|---|---|
| `!a` `!b` `!mid` | Tấn công A, B hoặc mid |
| `!fake a` `!fake b` `!split a` `!split b` | Fake một site hoặc chia đội qua mid |
| `!eco` `!force` `!save` | Eco, force buy hoặc giữ súng |
| `!drop` | Xin súng từ đồng đội |
| `!auto` | Để bot tự quyết định trở lại |
| `!rank p15k` | Đổi bậc hạng (chỉ chủ phòng/admin) |
| `!preset friendgroup` | Tải preset (chỉ chủ phòng/admin) |
| `!bots` | Hiện tất cả các lệnh |

## Khắc phục sự cố

- **Cài đặt thất bại:** kiểm tra xem sandbox và CS2 có nằm trên cùng ổ đĩa NTFS không.
- **Bot không phản hồi:** kiểm tra xem CS2-Bot-Improver đã được cài trong sandbox chưa. HumanBots không chạy nếu thiếu `BotControllerApi`.
- **Trước khi chơi trực tuyến:** đóng hẳn game ngoại tuyến rồi mở CS2 qua Steam như bình thường.

## Thông tin thêm (English)

- [Launcher và lệnh chat](../LAUNCHER.md)
- [Tính cách](../PERSONALITIES.md)
- [Kết quả đo](../RANK_BENCHMARKS.md)
- [Bản đồ tùy chỉnh](../CUSTOM_MAPS.md)
- [Máy chủ chuyên dụng](../../README.md#dedicated-server-admin)

Bạn thấy lỗi dịch? Hãy mở issue hoặc pull request.
