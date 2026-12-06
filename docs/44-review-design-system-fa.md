# ۴۴ — بازبینی: یکپارچگی دیزاین (یک سیستم واحد)

**وضعیت:** پیشنهاد؛ مجوز کد نیست. مرجع جهت بصری همچنان CLAUDE.md (بخش Visual و UI rules) است؛ این سند فقط می‌گوید چطور همهٔ صفحه‌ها از **همان** جهت پیروی کنند.
**تاریخ:** ۱۴۰۵/۰۹/۱۵ (۲۰۲۶-۱۲-۰۶)
**مبنا:** `main` در `653e2d7`؛ اندازه‌گیری خودکار روی `web/src/styles.css` و `*.tsx`. اسکرین‌شات زنده گرفته **نشده**.
**همراه:** [۴۱ ابهام‌ها](41-review-open-questions-fa.md) · [۴۲ امنیت و باگ](42-review-security-and-bugs-fa.md) · [۴۳ بهبودها](43-review-improvements-fa.md)

---

## ۱. خلاصه برای گوشی

دیزاین الان **یک سیستم نیست؛ پنج سیستم کنار هم است**: پنل، لینک مشتری (`tk-`)، ورود (`lg-`)، صورتحساب (`inv-`) و تصویرسازی معرفی (`mech-`/`intro-`). هر کدام رنگ، گردی گوشه، اندازهٔ متن و فاصلهٔ خودش را دارد.
توکن‌ها فقط برای **رنگ** و **حرکت** تعریف شده‌اند. برای فاصله، اندازهٔ متن، گردی، سایه و لایه (z-index) توکن نیست، پس هر صفحه عدد خودش را نوشته.

**پیشنهاد:** یک فایل توکن کامل + ۱۰ کامپوننت پایه + قاعدهٔ lint که عدد خام را رد کند. مهاجرت صفحه‌به‌صفحه، بدون تغییر ظاهر بزرگ.

---

## ۲. اندازه‌گیری امروز

| چیز | تعداد مقدار متفاوت | باید باشد |
|---|---|---|
| `border-radius` | **۴۲** (۱۲px، ۱۰px، ۱۴px، 1rem، 16px، 18px، 13px، 0.75rem…) | ۴ |
| `font-size` | **۴۳** (0.85، 0.8، 0.78، 0.72، 0.75، 0.82، 0.88، 0.92…rem) | ۶ |
| `gap` | **۴۶** (rem و px قاطی) | ۶ |
| `padding` | **۱۶۱** | از همان ۶ فاصله |
| `box-shadow` | **۳۶** | ۳ |
| `z-index` | **۱۲** (۱، ۲، ۴، ۵، ۱۰، ۲۰، ۴۰، ۴۵، ۵۰، ۶۰، ۷۰، ۲۰۰) | ۵ لایهٔ نام‌دار |
| `min-height` | **۳۷** | ۳ (۴۴/۴۸/۵۶) |
| `font-weight` | ۸ (۳۰۰ تا ۹۰۰) | ۳ (۴۰۰/۶۰۰/۷۰۰) — فونت فقط ۴۰۰ و ۷۰۰ بارگذاری می‌شود |
| breakpoint | ۹ (۵۲۰، ۵۶۰، ۶۴۰، ۷۲۰، ۹۰۰، ۹۶۰، ۹۶۱…) | ۲ |
| رنگ hex بیرون از توکن | **۱۰۴** (+۷۶ `rgba`) | نزدیک صفر |
| `!important` | ۶ | ۰ |
| کلاس CSS | ~۷۱۵ در یک فایل ۳٬۵۵۳ خطی | تقسیم بر اساس کامپوننت |

نکتهٔ فونت: فقط وزن ۴۰۰ و ۷۰۰ از IRANSans بارگذاری شده؛ ۴۱ جا ۸۰۰ و ۱۷ جا ۹۰۰ نوشته شده. مرورگر آن را «بولد مصنوعی» می‌کند و روی گوشی‌ها متفاوت دیده می‌شود.

---

## ۳. مشکل‌های اصلی (با نمونه)

### D1 — کامپوننت‌های هم‌معنی با نام‌های مختلف

| معنی | کلاس‌های امروز |
|---|---|
| نشان وضعیت | `badge`، `status-badge`، `status-pill`، `status-chip`، `kind-badge`، `license-badge`، `case-step-badge`، `tk-badge`، `tk-pill`، `inv-pill`، `cc-stage` |
| برچسب/تگ | `tag`، `case-tag`، `photo-tag`، `svc-pill`، `svc-tags`، `tk-chip` |
| تراشهٔ انتخابی | `chip`، `chips`، `chip-button`، `check-chip`، `day-chips` |
| دکمهٔ آیکن | `icon-button`، `icon-btn`، `tk-icon-button` |
| دکمهٔ متنی | `link`، `link-button`، `link-text`، `row-link`، `open-link`، `trash-link` |
| حالت خالی | `empty`، `empty-inline`، `empty-state`، `case-step-empty`، `tk-empty`، `tk-empty-bill` |
| کارت/بخش | ۶۹ کلاس که به card/hero/sheet/panel/section ختم می‌شوند |

### D2 — هیچ کامپوننت Button/Badge/Card در React نیست

۳۵۴ تگ `<button>` خام؛ هر بار کلاس، `disabled`، `aria-busy` و متن «در حال …» دستی نوشته می‌شود. ۱۲۴ بار `aria-busy` دستی. قاعدهٔ «Loading is always visible» به حافظهٔ هر توسعه‌دهنده سپرده شده است.

### D3 — صفحه‌های بیرونی خانوادهٔ جدا دارند

- **لینک مشتری** (`tk-`، ~۲۶۰ قاعده): واحد `px`، گوشهٔ ۲۲px/۱۷px، گرادیان سرمه‌ای ثابت `#183579 → #10285f → #0c1e49`، سبز `#72e59a`، متن سفید ثابت. hero و نشان‌ها در تم تیره/روشن یکسان‌اند و از `--accent` نمی‌خوانند (بقیهٔ `tk-` بخشی از توکن‌ها را می‌خواند؛ نیمه‌یکپارچه).
- **ورود** (`lg-`، ~۱۲۰ قاعده): همان گرادیان و رنگ‌های ثابت، `letter-spacing` روی کد.
- **معرفی/مکانیک** (`mech-`): نارنجی `#e07b2c` که در پالت برند ثبت نشده.
- همان گرادیان سرمه‌ای **۴ بار** کپی شده (`styles.css` خطوط ~۲۳۸۱، ۲۵۷۳، ۲۸۶۰، ۳۴۱۱).

### D4 — تزئین در تضاد با «کارت ساده»

CLAUDE.md: «Plain cards, clear borders». ولی ناوبری پایین «هالهٔ» سه‌لایه با `color-mix` و glow دارد (خط ~۲۸۳–۲۹۰)، hero لینک مشتری radial-gradient + سایهٔ ۴۶px دارد. طبق anti-slop هر تزئین باید بگوید به چه کاری می‌آید. پرسش از مالک در §۸.

### D5 — پیش‌فرض تم برعکس است

`:root` مقادیر **تیره** دارد و روشن با `[data-theme="light"]` می‌آید؛ در حالی که محصول پیش‌فرض روشن است (`main.tsx` با JS روشن می‌کند). تا JS اجرا شود صفحه یک لحظه تیره است و هر صفحه‌ای که `data-theme` نگیرد (یا JS خطا بدهد) تیره می‌شود.

### D6 — توکن‌های تکراری/مبهم

`--warn-bg` و `--warning-bg`؛ `--muted` و `--soft-text`؛ `--success` و `--stage-green`؛ `--danger` و `--stage-red`. معلوم نیست کدام برای چه است.

### D7 — قواعد خود پروژه نقض شده

- `<select>` بومی برای فهرست پویا: `billing.tsx:881,912,921` (گزارش خسارت، کار مرتبط، انجام‌دهنده) و `settings.tsx:898,1162` (نقش). قاعده: `SelectField` + `SelectSheet`.
- `letter-spacing` روی متن Persian/فرم: `styles.css:133,2128,2151,2397`. قاعده: روی متن فارسی نه.
- انتخاب‌گر تاریخ `JalaliDateField` با سه `<select>` (روز/ماه/سال) پیاده شده؛ قاعده می‌گوید «chipهای روز» (امروز/فردا/…). برای تاریخ دور قابل‌قبول است، ولی باید در قاعده ثبت شود.

---

## ۴. سیستم پیشنهادی: «Arte UI»

### ۴.۱ توکن‌ها (یک فایل `web/src/design/tokens.css`)

**رنگ — معنایی، نه ظاهری.** `:root` = روشن، `[data-theme="dark"]` = تیره.

| توکن | کاربرد |
|---|---|
| `--c-bg`، `--c-surface`، `--c-surface-2` | زمینه‌ها |
| `--c-border`، `--c-border-strong` | خط‌ها |
| `--c-text`، `--c-text-muted`، `--c-text-subtle` | متن (جای `--muted`/`--soft-text`) |
| `--c-accent`، `--c-accent-soft`، `--c-on-accent` | برند سرمه‌ای |
| `--c-success`، `--c-success-soft` | فقط آماده/موفق |
| `--c-warning`، `--c-warning-soft` | انتظار/هشدار |
| `--c-danger`، `--c-danger-soft` | خطا/تأخیر جدی/لغو |
| `--c-info`، `--c-info-soft` | اطلاع |
| `--brand-hero` | **همان** گرادیان سرمه‌ای، یک بار تعریف |
| `--brand-orange` | اگر نارنجی تصویرسازی می‌ماند، رسمی شود |

رنگ مرحله‌ها (`--stage-*`) به «تُن» نگاشت شوند: خاکستری=neutral، آبی=info، نارنجی=warning، سبز=success، قرمز=danger. teal حذف یا دلیل‌دار.

**فاصله (پایهٔ ۴px):** `--s-1: 4px` · `--s-2: 8px` · `--s-3: 12px` · `--s-4: 16px` · `--s-5: 24px` · `--s-6: 32px`.

**متن:** `--t-xs: 0.75rem` · `--t-sm: 0.85rem` · `--t-md: 1rem` · `--t-lg: 1.15rem` · `--t-xl: 1.35rem` · `--t-num: 1.6rem` (عدد بزرگ مبلغ). وزن: ۴۰۰ / ۷۰۰ (و ۶۰۰ فقط اگر فونتش اضافه شود).

**گوشه:** `--r-sm: 8px` (تراشه، ورودی کوچک) · `--r-md: 12px` (ورودی، دکمه) · `--r-lg: 16px` (کارت) · `--r-full: 999px` (pill).

**سایه:** `--e-0: none` · `--e-1` (کارت شناور) · `--e-2` (sheet/dialog). هیچ glow.

**لایه:** `--z-sticky: 10` · `--z-nav: 20` · `--z-sheet: 40` · `--z-toast: 50` · `--z-overlay: 60`.

**اندازهٔ لمس:** `--hit: 48px` (همه)، `--hit-sm: 44px` (فقط ردیف‌های فشرده).

**breakpoint:** فقط `640px` (گوشی ← تبلت) و `960px` (تبلت ← دسکتاپ).

### ۴.۲ ده کامپوننت پایه (`web/src/design/`)

| کامپوننت | جایگزین | نکته |
|---|---|---|
| `Button` (`variant`: primary/secondary/ghost/danger/link؛ `size`؛ `busy` + `busyLabel`) | ۳۵۴ `<button>` | `busy` خودش `disabled`+`aria-busy`+متن را می‌گذارد؛ قاعدهٔ Loading خودکار می‌شود |
| `IconButton` | ۳ نوع فعلی | `aria-label` اجباری در نوع TS |
| `Badge` (`tone`: neutral/info/success/warning/danger) | ۱۱ کلاس نشان | همیشه متن دارد؛ رنگ تنها علامت نیست |
| `Tag` (قابل حذف) | ۶ کلاس تگ | |
| `Chip` (انتخابی، تک/چند) | ۵ کلاس تراشه | |
| `Card` + `Section` (جمع‌شونده) | ۶۹ کلاس کارت/بخش | «یک واقعیت، یک جا» (skill `arte-no-duplicate-ui`) |
| `EmptyState` (عنوان، توضیح، اقدام اول) | ۶ کلاس خالی | قاعدهٔ «Empty states teach» |
| `Money` / `Num` | `formatNumber` پراکنده | ریال← تومان، گروه‌بندی، ارقام فارسی، `tabular-nums` |
| `Field` (هست) + `SelectField`/`SelectSheet` (هست) + `NumberInput`/`MobileInput` (هست) | — | فقط اجباری شوند |
| `Splash` / `Skeleton` | `splash`، `lg-spinner` | |

`BottomSheet`، `SheetOption`، `Combobox`، `JalaliDateField` موجودند و می‌مانند؛ فقط به توکن‌ها وصل شوند.

### ۴.۳ صفحه‌های بیرونی

لینک مشتری و ورود **همان** توکن‌ها و کامپوننت‌ها را مصرف کنند. هویت «برندی» با یک چیز ساخته شود: `--brand-hero` روی کارت بالای صفحه. بقیهٔ کارت‌ها همان `Card` پنل. واحد `px` به توکن تبدیل شود.
لینک مشتری باید از تم دستگاه پیروی کند (`prefers-color-scheme`)؛ مشتری انتخاب تم در تنظیمات ندارد.

---

## ۵. قواعد نگهبان (تا دوباره پراکنده نشود)

1. **stylelint** در CI:
   - `color-no-hex` و `function-disallowed-list: [rgb, rgba]` بیرون از `tokens.css`.
   - `declaration-property-value-allowed-list` برای `font-size`، `border-radius`، `gap`، `padding`، `margin`، `z-index`، `box-shadow` ← فقط `var(--…)`، `0`، `auto`، `inherit`.
   - `letter-spacing` فقط در کلاس‌های عددی (`.code`، `.plate`).
2. **ESLint** (`no-restricted-syntax`): `<button>` و `<select>` خام بیرون از `design/` ممنوع (با هشدار شروع، بعد خطا).
3. **Delivery Gate** anti-slop در CLAUDE.md یک بند بگیرد: «فقط توکن و کامپوننت Arte UI؛ عدد خام = FAIL».
4. یک صفحهٔ `/?design` (فقط development) که همهٔ کامپوننت‌ها را در هر دو تم نشان دهد؛ مرجع اسکرین‌شات E2E (سند ۴۳ I6).

---

## ۶. نگاشت کلاس‌های فعلی ← سیستم جدید (نمونه)

| فعلی | جدید |
|---|---|
| `className="primary"` | `<Button variant="primary">` |
| `className="secondary"` | `<Button variant="secondary">` |
| `className="danger"` / `danger-outline` | `<Button variant="danger">` / `variant="danger" outline` |
| `className="link"`، `link-button`، `row-link`، `trash-link` | `<Button variant="link">` |
| `badge warn`، `status-pill`، `tk-pill`، `inv-pill` | `<Badge tone="warning">` |
| `stage-bg-orange` + `stage-orange` | `<Badge tone={stageTone(stage)}>` |
| `check-chip on` | `<Chip selected>` |
| `empty-state`، `tk-empty` | `<EmptyState>` |
| `--muted` / `--soft-text` | `--c-text-muted` / `--c-text-subtle` |
| `--warn-bg` / `--warning-bg` | `--c-warning-soft` |

---

## ۷. فاز مهاجرت (کوچک‌ترین قطعهٔ مفید اول)

| فاز | کار | اندازه | ریسک دیداری |
|---|---|---|---|
| ۰ | `tokens.css` با **نام‌های جدید که به مقدارهای فعلی اشاره می‌کنند** (alias). `:root` روشن شود. هیچ تغییر دیداری. | کوتاه | هیچ |
| ۱ | `Button`، `Badge`، `EmptyState`، `Money`. stylelint در حالت هشدار. | متوسط | کم |
| ۲ | صفحهٔ پرونده (`cases.tsx`، `billing.tsx`، `services.tsx`) به کامپوننت‌ها؛ ۴۲ گوشه ← ۴؛ اندازهٔ متن ← ۶. | متوسط | متوسط — اسکرین‌شات قبل/بعد |
| ۳ | لینک مشتری و ورود به همان توکن‌ها؛ گرادیان یک‌جا. | متوسط | متوسط — مشتری واقعی می‌بیند |
| ۴ | بقیهٔ صفحه‌ها؛ stylelint/ESLint از هشدار به خطا. شکستن `styles.css`. | زیاد | کم |

هر فاز: PR جدا، اسکرین‌شات ۳۷۵px در هر دو تم، Delivery Gate anti-slop.

---

## ۸. پرسش از مالک

1. **هالهٔ ناوبری پایین و glowها** (D4) بمانند یا به «کارت ساده» برگردند؟ — پیشنهاد من: حذف glow، یک خط/پس‌زمینهٔ ساده برای تب فعال.
2. **نارنجی تصویرسازی** (`#e07b2c`) رنگ رسمی برند شود؟ — پیشنهاد: بله ولی فقط در تصویرسازی، نه دکمه/وضعیت (نارنجی وضعیت = انتظار).
3. **لینک مشتری تیره** هم داشته باشد؟ — پیشنهاد: بله، از تنظیم گوشی.
4. **وزن ۸۰۰/۹۰۰**: فایل فونت ExtraBold اضافه شود یا همه ۷۰۰ شوند؟ — پیشنهاد: ۷۰۰ (حجم کمتر).
5. **شروع از کدام فاز؟** — پیشنهاد: فاز ۰ و ۱ با هم، چون ظاهر را عوض نمی‌کنند و جلوی پراکندگی تازه را می‌گیرند.
