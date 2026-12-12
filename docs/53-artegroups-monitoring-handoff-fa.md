# ۵۳ — درخواست کار ArteGroups: API پایش (handoff)

**وضعیت:** فاز ۱ پیاده‌سازی‌شده در کد (`src/Arte.Api/Monitoring/`) — تست integration نیازمند Docker/Testcontainers؛ deploy توکن روی سرور باقی است  
**تاریخ handoff:** ۱۴۰۴/۱۲/۲۱ (۲۰۲۶-۰۳-۱۱)  
**از:** ArteGroups / `panel.artepersia.com`  
**به:** پیاده‌ساز Arte Service  
**اولویت:** اتصال متریک‌های محصول به پنل مرکزی  
**محصول در scope:** فقط Arte Service  

منبع اصلی این handoff در ArteGroups:

`F:\reza\Arte Groups\docs\15-arte-service-handoff-request-fa.md`

جزئیات فنی بیشتر:

- قرارداد پنل: `F:\reza\Arte Groups\docs\13-arte-service-monitoring-api.md`
- برنامهٔ داخلی: [`52-plan-artegroups-monitoring-api-fa.md`](52-plan-artegroups-monitoring-api-fa.md)

---

## هدف یک‌خطی

یک API فقط‌خواندنی بسازید تا پنل `panel.artepersia.com` بتواند متریک‌های فروش/مصرف Arte Service را بدون PII و بدون نوشتن نشان دهد.

---

## تصمیم‌های قفل‌شدهٔ مالک (اجرا کنید)

| موضوع | تصمیم |
|---|---|
| محصول | فقط Arte Service |
| دامنهٔ مصرف‌کننده | `panel.artepersia.com` |
| تقویم «ماه جاری» | **شمسی (جلالی) در timezone تهران** — نه میلادی |
| timezone | `Asia/Tehran` |
| واحد پول پاسخ | تومان (`IRT`)؛ تبدیل از ریال: `toman = floor(rials / 10)` |
| نوشتن از پنل | ممنوع |
| PII | ممنوع (نام، موبایل، ایمیل، متن پیامک، جزئیات پرونده) |

### تعریف شروع ماه شمسی

`month_to_date` = از **۰۰:۰۰:۰۰ اول ماه شمسی جاری در `Asia/Tehran`** تا لحظهٔ `generated_at`.

در پاسخ JSON:

- `timezone`: همیشه `"Asia/Tehran"`
- `calendar`: `"jalali"` (فیلد اجباری جدید در ریشهٔ پاسخ — نسخه قرارداد همچنان `1`؛ در `definition` متریک‌های MTD بنویسید `jalali_month_to_date_tehran`)
- متریک‌های MTD در `definition` عبارت `jalali_month_to_date_tehran` داشته باشند

---

## Endpoint الزامی

```http
GET /api/v1/monitoring/summary
Authorization: Bearer <MONITORING_TOKEN>
```

| قاعده | مقدار |
|---|---|
| روش | فقط GET → غیر از آن `405` |
| بدون/توکن غلط | `401` |
| TenantId | لازم نیست (تجمیع کل پلتفرم) |
| لایسنس middleware | معاف (مثل `/health`) |
| Header پاسخ | `X-Contract-Version: 1` و `Cache-Control: no-store` |
| URL پس از deploy | `https://service.artepersia.com/api/v1/monitoring/summary` |

توکن فقط در secrets سرور Arte Service (`Monitoring__Token` / `MONITORING_TOKEN`). در git و chat نگذارید.

---

## شش متریک اجباری

| id | عنوان | بازه | تعریف اجرایی |
|---|---|---|---|
| `users_total` | تعداد کاربران | لحظه‌ای | همهٔ `Users`؛ موبایل Open Mode `09000000000` حذف |
| `new_users_mtd` | کاربر جدید ماه جاری | ماه شمسی جاری | همان فیلتر؛ `CreatedAt >= startOfJalaliMonthTehran` |
| `branches_total` | تعداد شعبه | لحظه‌ای | `Tenants` با `IsActive == true` (شعبه = Tenant) |
| `sms_charge_toman` | شارژ تومانی پیامک | ماه شمسی جاری | شارژ کیف (top-up) تأییدشده؛ پایه بدون مالیات؛ ریال→تومان |
| `package_purchases_count` | تعداد خرید بسته | ماه شمسی جاری | `Licenses` با `Kind == "paid"` و حذف‌نشده در ماه شمسی |
| `package_purchases_amount_toman` | مبلغ خرید بسته | ماه شمسی جاری | `SUM(PriceRials)/10` روی همان مجموعه |

قواعد مقدار:

- اگر منبع معتبر صفر ردیف دارد → `value: 0`
- اگر اصلاً قابل محاسبه نیست → `value: null` + `"state": "not_available"`
- صفر جعلی برای «نمی‌دانیم» ممنوع

جزئیات query و فیلترها: سند [`52`](52-plan-artegroups-monitoring-api-fa.md) — فقط بند «ماه میلادی» با **ماه شمسی** این سند جایگزین شده است.

---

## شکل پاسخ (خلاصه)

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
    },
    {
      "id": "new_users_mtd",
      "label": "کاربر جدید ماه جاری",
      "value": 19,
      "unit": "count",
      "period": "month_to_date",
      "definition": "jalali_month_to_date_tehran",
      "updated_at": "2026-03-11T22:30:00+03:30"
    },
    {
      "id": "branches_total",
      "label": "تعداد شعبه",
      "value": 14,
      "unit": "count",
      "period": "point_in_time",
      "definition": "active_tenants",
      "updated_at": "2026-03-11T22:30:00+03:30"
    },
    {
      "id": "sms_charge_toman",
      "label": "شارژ تومانی پیامک",
      "value": 2450000,
      "unit": "money",
      "currency": "IRT",
      "period": "month_to_date",
      "definition": "jalali_month_to_date_tehran",
      "updated_at": "2026-03-11T22:30:00+03:30"
    },
    {
      "id": "package_purchases_count",
      "label": "تعداد خرید بسته",
      "value": 37,
      "unit": "count",
      "period": "month_to_date",
      "definition": "jalali_month_to_date_tehran",
      "updated_at": "2026-03-11T22:30:00+03:30"
    },
    {
      "id": "package_purchases_amount_toman",
      "label": "مبلغ خرید بسته",
      "value": 18900000,
      "unit": "money",
      "currency": "IRT",
      "period": "month_to_date",
      "definition": "jalali_month_to_date_tehran",
      "updated_at": "2026-03-11T22:30:00+03:30"
    }
  ]
}
```

هر شش `id` بالا باید در `metrics[]` باشند.

---

## خارج از این درخواست

- Alma و محصولات دیگر
- بک‌لاگ شبیه Jira/Linear داخل Arte Service
- KPI پرونده/خدمت (بعداً)
- هر mutation از پنل مرکزی

---

## تحویل به ArteGroups (چک‌لیست)

بعد از merge + deploy روی production این‌ها را برگردانید (توکن خام در chat ننویسید):

1. تأیید که URL این است: `https://service.artepersia.com/api/v1/monitoring/summary`
2. یک نمونهٔ JSON واقعی (اعداد واقعی یا staging) با `calendar: "jalali"`
3. تأیید تعاریف یک‌خطی هر شش متریک
4. اینکه توکن در `.env` سرور گذاشته شده و چطور به مالک پنل داده می‌شود (مثلاً فقط در secrets سرور پنل، نه در git)
5. نتیجهٔ smoke:

```bash
curl -sS -H "Authorization: Bearer $ARTE_SERVICE_MONITORING_TOKEN" \
  -H "Accept: application/json" \
  "https://service.artepersia.com/api/v1/monitoring/summary"
```

انتظار: `200` + شش متریک + بدون PII

---

## دستور شروع

مالک تأیید کرده: **پیاده‌سازی فاز ۱ سند ۵۲ را شروع کنید** با اصلاح تقویم به **ماه شمسی تهران**.

مرجع پیاده‌سازی داخل repo:

- این سند (۵۳) = تصمیم‌های قفل‌شده + چک‌لیست تحویل
- سند [`۵۲`](52-plan-artegroups-monitoring-api-fa.md) = ساختار کد، تست‌ها، فازها، نگاشت جداول

فقط بند «ماه میلادی» سند ۵۲ را با این سند جایگزین کنید: **ماه شمسی**.
