# ۵۲ — API پایش Arte Service برای ArteGroups

**وضعیت:** فاز ۱ در کد پیاده شد (`src/Arte.Api/Monitoring/`) — ماه شمسی؛ deploy + `MONITORING_TOKEN` روی سرور باقی است  
**تاریخ برنامه:** ۱۴۰۵/۰۹/۲۰ · **handoff:** [`۵۳`](53-artegroups-monitoring-handoff-fa.md) / ArteGroups `docs/15-…`  
**قرارداد مرجع:** `F:\reza\Arte Groups\docs\13-arte-service-monitoring-api.md` (نسخه قرارداد `1`)  
**مخاطب:** پیاده‌ساز Arte Service  
**مصرف‌کننده:** پنل مرکزی ArteGroups روی `panel.artepersia.com`

---

## درخواست مالک

۱. قرارداد API پایش ArteGroups را برای Arte Service آماده کن.  
۲. یک سند MD بده که بتوان همان را پیاده‌سازی کرد.

---

## هدف یک‌خطی

یک `GET` فقط‌خواندنی و امن بسازیم که پنل ArteGroups شش متریک اجباری فروش/مصرف را بدون PII و بدون نوشتن بخواند.

---

## امروز چه هست

| قطعه | واقعیت در کد |
|------|----------------|
| Endpoint پایش | فقط `GET /health` → `{ status: "ok" }` — مسیر `/api/v1/monitoring/*` نیست |
| توکن machine فقط‌خواندنی | نیست (فقط JWT کاربر / Open Mode / platform admin) |
| کاربر | `User` جدول `Users` — بدون soft-delete و بدون `IsActive` |
| شعبه | `Tenant` جدول `Tenants` — `IsActive`؛ موجودیت جدا به نام `Branch` نیست |
| شارژ پیامک | `SmsOrder` + `SmsOrderPayment` (مبالغ ریال)؛ میراث: `SmsChargeRequest` |
| خرید بسته لایسنس | سفارش/درگاه جدا نیست؛ اعطای دستی ادمین → ردیف `License` با `Kind` و `PriceRials` |
| واحد پول داخلی | ریال (`long`)؛ UI تومان؛ قرارداد ArteGroups تومان (`IRT`) |

---

## پیشنهاد پیاده‌سازی

### Endpoint

| مورد | مقدار |
|------|--------|
| روش | فقط `GET` — هر متد دیگر `405` |
| مسیر | `/api/v1/monitoring/summary` |
| Auth | `Authorization: Bearer <MONITORING_TOKEN>` |
| پاسخ | `application/json; charset=utf-8` |
| Header پاسخ | `X-Contract-Version: 1` و `Cache-Control: no-store` |
| Tenant middleware | این مسیر **بدون** نیاز به `TenantId`؛ فیلتر tenant اعمال نشود (تجمیع کل پلتفرم) |
| License middleware | از اجبار لایسنس **معاف** شود (مثل `/health`) |
| Rate limit | جدا؛ پیشنهاد اولیه ۶۰ req/min برای این مسیر |

URL تولید پیشنهادی بعد از deploy:

`https://service.artepersia.com/api/v1/monitoring/summary`

### شکل پاسخ (قرارداد ۱ — ثابت بماند)

فیلدهای ریشه و آرایهٔ `metrics` دقیقاً مطابق قرارداد ArteGroups.  
`product_id`: `"arte-service"`  
`product_name`: `"Arte Service"`  
`environment`: از تنظیمات (`ASPNETCORE_ENVIRONMENT` یا `Monitoring:Environment`) — production/staging  
`timezone`: همیشه `"Asia/Tehran"`  
`generated_at` / هر `updated_at`: ISO-8601 با offset تهران (`+03:30` یا DST اگر اعمال شد)

اگر متریکی قابل محاسبه نبود: `"value": null` و `"state": "not_available"` — صفر جعلی ممنوع.

### Auth — توکن monitoring

- مقدار فقط در secrets سرور: `deploy/.env` → مثلاً `MONITORING_TOKEN` / `Monitoring__Token`
- داخل git نباشد؛ در لاگ و chat نوشته نشود
- مقایسه با `CryptographicOperations.FixedTimeEquals` روی بایت‌های UTF-8 (یا hash ثابت از پیش)
- بدون توکن / نامعتبر → `401`
- اگر بعداً scope اضافه شد و ناکافی بود → `403` (فعلاً یک scope کافی است: `monitoring.read`)
- این توکن JWT کاربر نیست و refresh ندارد
- توصیه‌شده برای production: IP allowlist از env (مثلاً IP سرور پنل ArteGroups)
- Audit: یک `AuditEvent` یا لاگ ساخت‌یافته با type مثل `monitoring.summary_read` — **بدون** خود توکن؛ IP و نتیجهٔ status کافی است

---

## تعریف متریک‌ها روی دادهٔ واقعی (پیشنهاد قفل‌شونده)

Timezone همهٔ بازه‌های MTD: `Asia/Tehran`.  
شروع ماه = **۰۰:۰۰:۰۰ اول ماه شمسی (جلالی) جاری در تهران** — قفل‌شده در handoff ۱۵/۵۳ (نه میلادی).  
در ریشهٔ JSON فیلد اجباری `calendar: "jalali"`؛ در `definition` متریک‌های MTD: `jalali_month_to_date_tehran`.  
تبدیل پول: `toman = floor(rials / 10)` (مبلغ‌ها مضرب ۱۰ هستند).

### ۱) `users_total`

| مورد | تعریف پیشنهادی |
|------|----------------|
| منبع | `Users` |
| فیلتر | همهٔ ردیف‌ها؛ `IsPlatformAdmin` **حذف نشود** مگر مالک بخواهد (ادمین‌ها هم حساب کاربری‌اند) |
| حذف | فلگ تست رسمی روی User نیست؛ موبایل Open Mode `09000000000` را از شمارش **حذف کن** |
| واحد / بازه | `count` / `point_in_time` |
| `definition` | `users_excluding_open_mode_mobile` |

**نکته:** «کاربر» = شخص با موبایل (`User`)، نه تعداد `Membership`. یک نفر در چند شعبه یک بار شمرده می‌شود.

### ۲) `new_users_mtd`

| مورد | تعریف پیشنهادی |
|------|----------------|
| منبع | همان `Users` با همان فیلتر شمول/حذف |
| شرط زمان | `CreatedAt >= startOfJalaliMonthTehran` و `CreatedAt < now` |
| واحد / بازه | `count` / `month_to_date` |
| `definition` | `jalali_month_to_date_tehran` |

### ۳) `branches_total`

| مورد | تعریف پیشنهادی |
|------|----------------|
| منبع | `Tenants` |
| فیلتر | `IsActive == true` |
| دمو/تست | فیلد «دمو» روی Tenant نیست؛ همهٔ شعب فعال شمرده می‌شوند |
| واحد / بازه | `count` / `point_in_time` |
| `definition` | `active_tenants` |

`Organization` (برند) در این متریک نیست؛ شعبه = Tenant.

### ۴) `sms_charge_toman`

| مورد | تعریف پیشنهادی |
|------|----------------|
| معنی | **شارژ کیف پیامک (top-up)**، نه هزینهٔ ارسال |
| منبع اصلی | `SmsOrders` با `Status == "approved"` |
| مبلغ | `SUM(BaseAmountRial) / 10` → تومان (بدون مالیات؛ مالیات جدا از «شارژ اعتبار» است) |
| زمان | `ReviewedAt` اگر پر است، وگرنه `CreatedAt`؛ هر دو در بازهٔ ماه جاری تهران |
| میراث | `SmsChargeRequest` با status approved را **شمارش نکن** اگر `ChargeRequestId` روی order لینک شده (dual-write). فقط order معیار است. شارژهای میراث بدون order: فعلاً یا در phase ۲ اضافه شوند یا `not_available` نگذار — ترجیح: در همان query، approvedهای بدون order معادل را با `AmountRial` جمع کن تا عدد کامل باشد |
| واحد / ارز / بازه | `money` / `IRT` / `month_to_date` |
| `definition` | `jalali_month_to_date_tehran` |

اگر هیچ سفارش تأییدشده‌ای در ماه نبود → `value: 0` (منبع معتبر صفر است)، نه `not_available`.

### ۵) `package_purchases_count`

| مورد | تعریف پیشنهادی |
|------|----------------|
| معنی | تعداد **اعطای لایسنس پولی** در ماه جاری (تا وقتی سفارش درگاه لایسنس ساخته نشده) |
| منبع | `Licenses` |
| فیلتر | `Kind == "paid"` و `DeletedAt == null` و `CreatedAt` در ماه جاری تهران |
| حذف | `trial` و `gift` |
| واحد / بازه | `count` / `month_to_date` |
| `definition` | `jalali_month_to_date_tehran` |

### ۶) `package_purchases_amount_toman`

| مورد | تعریف پیشنهادی |
|------|----------------|
| منبع | همان مجموعهٔ متریک ۵ |
| مبلغ | `SUM(PriceRials) / 10` |
| واحد / ارز / بازه | `money` / `IRT` / `month_to_date` |
| `definition` | `jalali_month_to_date_tehran` |

وقتی فاز رسید/درگاه لایسنس (سند ۴۹) آمد، `definition` و منبع عوض می‌شود و `contract_version` یا نسخهٔ تعریف متریک باید bump شود — فعلاً grant دستی منبع authoritative است.

### `health` داخل پاسخ

- اگر همهٔ متریک‌های اجباری مقدار معتبر (`number >= 0`) دارند: `"status": "ok"`, `"message": null`
- اگر حداقل یکی `not_available` است: `"status": "degraded"`, پیام کوتاه غیرحساس
- خطای داخلی قبل از ساخت JSON: HTTP `500` با پیام غیرحساس (جزئیات exception برنگردد)

---

## ساختار کد پیشنهادی

```text
src/Arte.Api/Monitoring/
  MonitoringEndpoints.cs      // MapMonitoring
  MonitoringAuth.cs           // validate bearer token + optional IP allowlist
  MonitoringSummaryService.cs // queries + month window helper
  MonitoringDtos.cs           // response records matching contract JSON

tests/Arte.Tests/
  MonitoringSummaryTests.cs   // 200 / 401 / 405 / metric math / no PII keys
```

ثبت در `Program.cs`: `MonitoringEndpoints.MapMonitoring(app);`  
قبل از middlewareهایی که tenant اجباری می‌کنند، یا با `.AllowAnonymous()` + فیلتر دستی توکن.

پیکربندی نمونه (نام‌ها قابل تنظیم):

```text
Monitoring__Token=***          # فقط در .env سرور
Monitoring__Environment=production
Monitoring__AllowedIps=        # خالی = بدون allowlist؛ در prod پر شود
Monitoring__RateLimitPerMinute=60
```

`init-env.sh` / مستند deploy: تولید توکن تصادفی طولانی و نوشتن در `.env` بدون echo به chat.

---

## چه چیزی عوض نمی‌شود

- هیچ mutation از پنل مرکزی
- هیچ PII در پاسخ (نام، موبایل، ایمیل، متن پیامک، جزئیات پرونده، توکن کاربر)
- اتصال مستقیم DB از ArteGroups ممنوع؛ فقط این HTTP API
- موجودیت باشگاه/ورزش داخل `Arte.Core` اضافه نمی‌شود

---

## اثر روی نقش‌ها

| نقش | اثر |
|-----|-----|
| مالک شعبه / پرسنل | هیچ UI جدید داخل اپ تعمیرگاه |
| ادمین پلتفرم Arte Service | همچنان ادمین محلی؛ این API مال پنل Groups است |
| ArteGroups | می‌تواند کارت‌های مصرف/فروش را با دادهٔ واقعی پر کند |
| مشتری نهایی | هیچ |

لایسنس/قیمت‌گذاری: این API خودش add-on فروشی نیست؛ فقط گزارش است.

---

## فازها

### فاز ۱ — قرارداد زنده (اندازه: متوسط) ← کوچک‌ترین قطعهٔ مفید

- Auth توکن + `GET /api/v1/monitoring/summary`
- شش متریک با تعاریف بالا
- Headerهای قرارداد، rate limit ساده، audit بدون توکن
- تست‌ها
- مقداردهی `MONITORING_TOKEN` روی سرور بعد از merge

### فاز ۲ — سخت‌سازی (کوتاه)

- IP allowlist اجباری در production
- متریک‌های اختیاری بعدی فقط با bump قرارداد ArteGroups
- وقتی سفارش لایسنس ساخته شد: مهاجرت تعریف متریک ۵ و ۶ + نسخه

### بعداً (خارج از این کار)

- متریک‌های عملیاتی پرونده (backlog، تحویل، …) از سند `04-arte-service` در ArteGroups
- Alma و سایر محصولات
- نوشتن از پنل مرکزی
- داشبورد داخل اپ تعمیرگاه برای همین اعداد

---

## تست‌ها (همان PR)

| سناریو | انتظار |
|--------|--------|
| Bearer معتبر | `200` + JSON با `contract_version: 1` و `calendar: "jalali"` و هر ۶ `id` |
| بدون Authorization | `401` |
| توکن غلط | `401` |
| `POST` روی همان مسیر | `405` |
| مرز ماه شمسی | رکورد قبل از ۰۰:۰۰ اول ماه شمسی تهران در MTD نیاید |
| ماه خالی SMS/لایسنس | مقدار `0` نه null |
| یک User با دو Membership | در `users_total` یک بار |
| License `gift`/`trial` | در خرید بسته نیاید |
| License soft-deleted | نیاید |
| SmsOrder `pending`/`rejected` | در شارژ نیاید |
| پاسخ | کلیدهایی شبیه mobile/name/email/token نداشته باشد |
| تبدیل ریال→تومان | مثلاً `100000` ریال → `10000` تومان |

Docker/Testcontainers طبق قاعدهٔ پروژه؛ اگر لوکال نشد تا CI سبز نشود «تمام» اعلام نشود.

---

## چک‌لیست تحویل به ArteGroups (بعد از deploy)

1. URL کامل endpoint  
2. نمونهٔ پاسخ واقعی (بدون افشای توکن)  
3. تعریف یک‌خطی هر متریک (همان `definition`های بالا)  
4. نحوهٔ ساخت/چرخش توکن (rotate در `.env` + restart api) — بدون مقدار توکن در chat  
5. محیط: `production` یا `staging`

نمونهٔ smoke:

```bash
curl -sS -H "Authorization: Bearer $ARTE_SERVICE_MONITORING_TOKEN" \
  -H "Accept: application/json" \
  "https://service.artepersia.com/api/v1/monitoring/summary"
```

---

## تصمیم‌های قفل‌شده (دیگر باز نیست)

| # | موضوع | تصمیم |
|---|------|--------|
| ۱ | تقویم MTD | **شمسی (جلالی) تهران** — handoff ۱۵/۵۳ |
| ۲ | `users_total` و platform admin | شامل؛ فقط موبایل Open Mode حذف |
| ۳ | مبلغ SMS | پایه بدون مالیات (`BaseAmountRial`) |
| ۴ | خرید بسته تا قبل از درگاه | grant دستی `License.Kind == paid` |
| ۵ | IP allowlist | فاز ۲ اگر IP پنل از روز اول مشخص نبود |
| ۶ | شعب غیرفعال | خارج از `branches_total` |

جزئیات handoff و چک‌لیست تحویل: [`۵۳`](53-artegroups-monitoring-handoff-fa.md).

---

## مرجع قرارداد پاسخ (خلاصه)

```json
{
  "contract_version": 1,
  "product_id": "arte-service",
  "product_name": "Arte Service",
  "environment": "production",
  "calendar": "jalali",
  "generated_at": "2026-03-11T22:30:00+03:30",
  "timezone": "Asia/Tehran",
  "health": { "status": "ok", "message": null },
  "metrics": [
    {
      "id": "users_total",
      "label": "تعداد کاربران",
      "value": 128,
      "unit": "count",
      "period": "point_in_time",
      "definition": "users_excluding_open_mode_mobile",
      "updated_at": "2026-03-11T22:30:00+03:30"
    }
  ]
}
```

شش `id` اجباری:  
`users_total` · `new_users_mtd` · `branches_total` · `sms_charge_toman` · `package_purchases_count` · `package_purchases_amount_toman`

---

## قدم بعدی

فاز ۱ را طبق این سند + [`۵۳`](53-artegroups-monitoring-handoff-fa.md) پیاده کنید (مالک در handoff دستور شروع داده است).
