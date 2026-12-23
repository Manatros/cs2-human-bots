**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · **العربية** · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

<div dir="rtl">

# CS2 HumanBots: بوتات CS2 تلعب مثل البشر ومضبوطة حسب الرتبة

بوتات للعبة Counter-Strike 2 مضبوطة وفق تسجيلات حقيقية من طوري Premier وCompetitive: ‏13 مستوى للرتب، و19 شخصية، وفرق مختلطة الرتب، وتثبيت للعب دون اتصال منفصل عن مجلد Steam.

*هذه نسخة مختصرة. المرجع الكامل هو [ملف README بالإنجليزية](../../README.md).*

> **للعب دون اتصال فقط.** مشروع مجتمعي غير رسمي وغير معتمد من Valve، واستخدامه على مسؤوليتك. **لا تثبّت** المود أبدًا في مجلد Steam الحقيقي، و**لا تستخدمه** أبدًا على خوادم محمية بنظام VAC أو منصات مثل FACEIT. ينشئ برنامج التثبيت نسخة منفصلة، ويبدأ المشغّل اللعبة دائمًا بالخيارات `-insecure +sv_lan 1`. اقرأ [SECURITY_VAC.md](../../SECURITY_VAC.md) أولًا.

## ما الذي تقدمه البوتات؟

- **ضبط وفق تسجيلات حقيقية:** تُقارن نسبة إصابات الرأس وعدد القنابل في الجولة وضررها ومسافة المواجهات وعمليات الـ trade بمباريات لاعبين حقيقيين.
- **19 شخصية:** لاعبون هجوميون ومتوازنون ودفاعيون في خمسة أدوار، إضافة إلى شخصيات SoloQ المعروفة. يمكن تعديلها في `personalities.json`.
- **فرق مختلطة:** لاعبون من 5k إلى 25k في الفريق نفسه، كما في مجموعة أصدقاء حقيقية.
- **قرارات بشرية:** خداع ومواقف clutch وجولات توفير وإعطاء أسلحة للزملاء وأخطاء تناسب الرتبة.
- **أوامر عبر الدردشة أو الـ ping:** أخبر زملاءك بوجهتهم دون فتح وحدة التحكم.
- **الخرائط المخصصة:** اختبر مع البوتات خرائط الورشة أو الخرائط التي صممتها.

## البدء السريع (Windows)

1. نزّل [ملف ZIP للإصدار](https://github.com/Manatros/cs2-human-bots/releases) و[CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver) وفك ضغطهما.
2. شغّل `launcher\Launch-HumanBots.bat` (بدءًا من v1.3.0) وجهّز البيئة المعزولة. تحتاج إلى نحو 500 ميغابايت، ويجب أن تكون على قرص NTFS نفسه الذي توجد عليه CS2.
3. اختر الخريطة والإعداد الجاهز ثم ابدأ اللعب دون اتصال.

للعمل دون المشغّل، استخدم PowerShell من داخل المجلد الذي فككت ضغطه:

</div>

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

<div dir="rtl">

## الرتب والإعدادات الجاهزة

| المجموعة | المعرّفات |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitive** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **المحترفون** | `pro` |
| **الإعدادات الجاهزة** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## أوامر دردشة اللعبة (بدءًا من v1.3.0)

| الأمر | النتيجة |
|---|---|
| `!a` `!b` `!mid` | مهاجمة A أو B أو الوسط |
| `!fake a` `!fake b` `!split a` `!split b` | خداع في أحد الموقعين أو الانقسام عبر الوسط |
| `!eco` `!force` `!save` | توفير المال أو الـ force buy أو الحفاظ على الأسلحة |
| `!drop` | طلب سلاح من زميل |
| `!auto` | إعادة القرار إلى البوتات |
| `!rank p15k` | تغيير الرتبة (للمضيف أو المشرف فقط) |
| `!preset friendgroup` | تحميل إعداد جاهز (للمضيف أو المشرف فقط) |
| `!bots` | عرض جميع الأوامر |

## حل المشكلات

- **فشل التثبيت:** تأكد من أن البيئة المعزولة وCS2 على قرص NTFS نفسه.
- **البوتات لا تستجيب:** تأكد من تثبيت CS2-Bot-Improver في البيئة المعزولة. لا يعمل HumanBots دون `BotControllerApi`.
- **قبل اللعب عبر الإنترنت:** أغلق نسخة اللعب دون اتصال تمامًا، ثم شغّل CS2 من Steam بالطريقة المعتادة.

## مزيد من المعلومات (English)

- [المشغّل وأوامر الدردشة](../LAUNCHER.md)
- [الشخصيات](../PERSONALITIES.md)
- [القياسات](../RANK_BENCHMARKS.md)
- [الخرائط المخصصة](../CUSTOM_MAPS.md)
- [الخادم المخصص](../../README.md#dedicated-server-admin)

هل وجدت خطأ في الترجمة؟ يمكنك فتح issue أو pull request.

</div>
