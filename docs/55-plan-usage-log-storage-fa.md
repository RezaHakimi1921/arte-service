# ۵۵ — ثبت رفتار کاربر، ذخیره‌سازی و انبار دادهٔ کوچک

**تاریخ:** ۲۰۲۶/۱۲/۱۲ · **مبنای کد:** `main` در `5772c45` · **وضعیت:** آمادهٔ پیاده‌سازی

## ۱) هدف و دامنه
بدانیم کاربر کجا وقت می‌گذارد، کجا خطا می‌خورد و کجا کار را رها می‌کند؛ و دادهٔ تمیز برای گزارش و AI بعدی داشته باشیم.

**تصمیم مالک:** فعلاً **هیچ پاک‌سازی یا آرشیو حذفی** نداریم. خلاصهٔ شبانه و بکاپ روی سرور.
**خارج از دامنه:** ضبط صفحه، کلیدهای تایپ‌شده، مدل AI، forecast، داشبورد گرافیکی.

## ۲) رویدادها (فهرست بسته)
| نام | props |
|---|---|
| `screen_view` | مدت ماندن روی صفحهٔ قبلی |
| `flow_start` / `flow_step` / `flow_done` / `flow_abandon` | `flow` (intake, payment, delivery, license, sms_charge)، `step` |
| `action` | `name` از فهرست ثابت |
| `form_error` | `field`، `code` (نه مقدار) |
| `api_error` | الگوی مسیر، کد وضعیت |

هر رویداد: `event_id` (UUID ساخت کلاینت)، `session_id`، `occurred_at`، `screen`، `app_version`، نوع دستگاه.
**ممنوع:** نام، موبایل، پلاک، مبلغ، متن آزاد، IP.

## ۳) دریافت
`POST /api/v1/usage/events` (نیازمند ورود)
- `TenantId`، کاربر و نقش از توکن خوانده می‌شوند، نه بدنه.
- حداکثر ۵۰ رویداد و ۳۲ کیلوبایت؛ نام و کلیدهای ناشناخته دور ریخته می‌شوند.
- پاسخ `202`. نوشتن با `Channel` محدود و یک `BackgroundService` دسته‌ای؛ اگر صف پر بود دور بریز و شمارش کن.
- جلسهٔ پشتیبانی آرته (`IsSupport`) و حالت دمو ثبت نشوند.

**کلاینت:** `web/src/usage.ts`؛ ارسال هر ۳۰ ثانیه، ۵۰ رویداد یا هنگام مخفی‌شدن صفحه (`fetch` با `keepalive`). خطا بی‌صدا؛ هیچ‌وقت UI منتظر نماند.

## ۴) دادهٔ خام
همان Postgres، schema جدا. EF پارتیشن را نمی‌سازد؛ migration با SQL خام و دسترسی با SQL (entity تعریف نشود).

```sql
create schema if not exists usage;
create table usage.events (
  event_id uuid not null,
  occurred_at timestamptz not null,
  received_at timestamptz not null default now(),
  tenant_id uuid not null, user_id uuid not null, role text not null,
  session_id uuid not null,
  name text not null, screen text, flow text, step text,
  duration_ms int, ok boolean,
  app_version text, device text,
  props jsonb,
  primary key (event_id, occurred_at)
) partition by range (occurred_at);
create index on usage.events (tenant_id, occurred_at);
create index on usage.events using brin (occurred_at);
create table usage.events_default partition of usage.events default;
```
- پارتیشن **ماهانه** (مرز UTC)؛ کار شبانه همیشه دو ماه جلوتر را بسازد.
- اگر ساعت گوشی بیش از ۴۸ ساعت اختلاف داشت، `occurred_at = received_at`.
- ارسال دوباره: `on conflict do nothing`.
- برآورد با **فرض** من (۱۰۰ شعبه × ۵ کاربر × ۳۰۰ رویداد): حدود ۱۵۰ هزار ردیف و چند ده مگابایت در روز. چون فعلاً حذف نداریم، حجم دیسک ماهانه دیده شود.

تاریخچهٔ پرونده (`CaseEvent`) و `AuditEvent` دادهٔ اصلی‌اند و وارد این سازوکار نمی‌شوند.

## ۵) انبار داده (schema `analytics`)
| جدول | دانه |
|---|---|
| `dim_date` | روز؛ میلادی و **جلالی** (سال، ماه، روز هفته، تعطیل) |
| `dim_tenant` | شعبه، نوع کسب‌وکار، تاریخ عضویت |
| `dim_member` | عضو و نقش |
| `fact_usage_daily` | روز × شعبه × نقش × رویداد × صفحه: تعداد، کاربر، نشست، میانگین و p95 مدت، خطا |
| `fact_flow_session` | هر اجرای flow: شروع، پایان، مدت، آخرین گام، تمام/رها |
| `fact_business_daily` | روز × شعبه: پذیرش، تحویل، دریافتی، نظرسنجی (از جدول‌های اصلی؛ پایهٔ forecast) |
| `job_run` | روز محاسبه‌شده، وضعیت، تعداد ردیف، خطا |

تعریف هر عدد `fact_business_daily` باید با گزارش‌های فعلی (سند ۵۰) یکی باشد.

## ۶) کار شبانه
- `BackgroundService`، ساعت ۰۲:۰۰ **تهران**؛ مرز روز هم تهران.
- تکرارپذیر: هر روز داخل یک تراکنش حذف و دوباره درج می‌شود (فقط در `analytics`).
- سه روز آخر دوباره حساب شوند (رویداد دیررس)؛ روزهای جاافتاده جبران شوند.
- `flow` بدون `flow_done` پس از ۳۰ دقیقه سکوت = رهاشده.

## ۷) بکاپ روی سرور
`deploy/backup.sh` الان روزانه dump و فایل‌ها را ۱۴ روز نگه می‌دارد.
1. dump روزانه: `--exclude-table-data='usage.events*'` تا حجمش زیاد نشود.
2. دادهٔ خام: هر شب dump ماه جاری؛ ماه بسته‌شده یک بار dump شود و **حذف نشود** (مشمول `find -delete` نباشد).
3. محل: پوشه‌ای بیرون از checkout مثل `/var/backups/arte`، مالک فقط کاربر سرویس (`700`).
4. پیشنهاد مهم: یک نسخهٔ رمزشده **بیرون از همین سرور**؛ با خرابی دیسک، بکاپ روی همان دیسک هم از بین می‌رود.
5. یک بار restore روی دیتابیس خالی آزمایش شود.

## ۸) دسترسی و حریم خصوصی
گزارش‌ها فقط برای ادمین پلتفرم. در «حریم خصوصی» سایت نوشته شود که رفتار کار با برنامه ثبت می‌شود.

## ۹) ترتیب PR و پذیرش
| # | دامنه | پذیرش |
|---|---|---|
| ۱ | schema، endpoint، writer | رویداد با tenant توکن ذخیره؛ تکراری دوبار ثبت نشود |
| ۲ | کلاینت و flow پذیرش | قطع سرور لاگ، کار کاربر را مختل نکند |
| ۳ | `analytics` و کار شبانه | اجرای دوبارهٔ یک روز، همان عدد |
| ۴ | بکاپ | restore آزمایشی موفق |

**تست:** سقف‌ها و نام ناشناخته؛ بدون ورود ۴۰۱؛ مرز نیمه‌شب تهران؛ نبود پارتیشن (رفتن به default).

## ۱۰) بعداً
سیاست نگهداری (پیشنهاد: خام ۳ ماه، خلاصه همیشه)، نمودار، تحلیل با AI.
