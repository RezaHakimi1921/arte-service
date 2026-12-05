# 06 — Architecture

## استک

| لایه | انتخاب | چرا |
|------|--------|-----|
| API | ASP.NET Core (.NET 10), Minimal APIs | تجربه ArtePos، کارایی، تایپ قوی |
| داده | PostgreSQL 16+ با EF Core (Npgsql) | `jsonb` برای Attributes/Event، Multi-tenant ساده |
| Background | `BackgroundService` داخل همان پروسه | SMS و Outbox؛ بدون صف جدا در MVP |
| فرانت | PWA: React + TypeScript + Vite | Mobile First، نصب روی گوشی، RTL |
| فایل | ذخیره S3-compatible (در Dev: دیسک محلی) | عکس پرونده |
| احراز هویت | OTP موبایل → JWT کوتاه‌مدت + Refresh Token در کوکی httpOnly | کاربر رمز یادش نمی‌ماند |
| استقرار | Docker Compose روی VPS (api + postgres + caddy) | مثل مسیر فعلی ArtePos |

> فرانت React است چون چند ده صفحه و فرم وابسته به Workflow داریم؛ با Vanilla JS (مثل PersonalWallet) سریع شروع می‌شود ولی در این مقیاس نگه‌داری سخت می‌شود.

## ساختار Repository

```text
ARTE-SERVICE/
├── docs/
├── src/
│   ├── Arte.Api/            ← Endpoints, Auth, DI, BackgroundServices
│   └── Arte.Core/           ← Domain entities, EF DbContext, Migrations, Services, Templates (JSON)
├── tests/
│   └── Arte.Tests/          ← xUnit + Testcontainers (Postgres واقعی)
├── web/                     ← PWA (React + Vite)
├── deploy/                  ← docker-compose, Caddyfile
└── Arte.slnx
```

> بازبینی اولیهٔ این یادداشت در ۱۴۰۵/۰۹/۰۴ روی `main` انجام شده بود؛ نسخهٔ مبنا برای این برش، merge commit شمارهٔ `73ffa3f` (PR #72) است. فایل راه‌حل `Arte.slnx` است و گردش CI (`.github/workflows/ci.yml`) هم آن را اجرا می‌کند. بقیهٔ این سند نمای اولیهٔ معماری است، نه فهرست زندهٔ endpointها.

دو پروژه کافی است (Modular Monolith). جدا کردن لایه‌ها فقط وقتی که واقعاً درد داشته باشیم.
داخل `Arte.Core` پوشه‌بندی بر اساس Feature: `Customers/`, `Cases/`, `Workflows/`, `Messaging/`, `Integrations/`.

## Multi-tenancy

- یک دیتابیس، ستون `TenantId` در همه جدول‌ها.
- `ITenantContext` از Claim توکن (`tid`) پر می‌شود.
- EF Core **Global Query Filter** روی `TenantId` برای همه موجودیت‌ها + تست خودکار که هر Entity جدید فیلتر داشته باشد.
- ایندکس‌ها همیشه با `TenantId` شروع می‌شوند.

## اصول

- **Timeline append-only:** هر Command که وضعیت را عوض می‌کند، در همان تراکنش `CaseEvent` (و در صورت لزوم `OutboxEvent` و `Message`) می‌نویسد.
- **Stage فقط از طریق Transition عوض می‌شود** (`CaseService.Transition(caseId, transitionId, reason)`)؛ هیچ endpointی `StageId` را مستقیم ست نمی‌کند.
- **Optimistic concurrency** روی Case (`xmin` در Postgres).
- مبالغ `long` به ریال؛ تاریخ‌ها `timestamptz` به UTC، نمایش شمسی در فرانت.
- API نسخه‌دار: `/api/v1/...`.

## API (نمای اولیه)

```text
POST /api/v1/auth/otp/request          POST /api/v1/auth/otp/verify
GET  /api/v1/me                        POST /api/v1/tenants        (onboarding از Template)

GET  /api/v1/customers?q=              POST /api/v1/customers
GET  /api/v1/customers/{id}            (با Assetها و Caseها)
POST /api/v1/customers/{id}/assets

GET  /api/v1/cases?stage=&category=&assignee=
POST /api/v1/cases                     (mobile + request → customer را پیدا/ایجاد می‌کند)
GET  /api/v1/cases/{id}                (شامل availableTransitions و primaryTransition)
POST /api/v1/cases/{id}/transitions/{transitionId}
POST /api/v1/cases/{id}/items          DELETE /api/v1/cases/{id}/items/{itemId}
POST /api/v1/cases/{id}/payments
POST /api/v1/cases/{id}/attachments
POST /api/v1/cases/{id}/approvals      GET/POST /p/approve/{token}   (عمومی)
POST /api/v1/cases/{id}/notes

GET  /api/v1/dashboard/attention
GET/PUT /api/v1/settings/workflow      GET/PUT /api/v1/settings/notifications
```

## امنیت

- OTP: ۵ رقمی، اعتبار ۲ دقیقه، حداکثر ۵ تلاش، hash شده در DB.
- لینک تأیید مشتری: توکن تصادفی ۱۲۸ بیتی، یک‌بار مصرف، انقضا ۴۸ ساعت.
- Webhook: امضای HMAC-SHA256.
- دسترسی: Role (`owner` / `supervisor` / `technician`) فقط پیش‌تنظیم است؛ بررسی‌ها همیشه روی Permission انجام می‌شود (`RequirePermission("cases.assign")`) تا استاد بتواند per نفر دسترسی بدهد. جزئیات در [03-domain-model](03-domain-model.md).

## هدف معماری مصوب برای گردش عمومی خدمات — هنوز کامل پیاده‌سازی نشده

- گردش عملیاتی باید از نوع خدمت اجرایی و حوزه‌های چندانتخابی Tenant پشتیبانی‌شده به دست آید؛ منطق API و UI نباید مرحله‌های تعمیر موتور را برای همهٔ خدمت‌ها فرض کند.
- هر `CaseService` گردش، وضعیت، درصد و ترتیب خودش را دارد. پرونده یک نمای جمع‌بندی است: پیشرفت آن میانگین برابر درصد همهٔ خدمت‌های لغونشده است (خدمت شروع‌نشده صفر است) و وضعیت کلی از دسته/وضعیت همان خدمت‌ها مشتق می‌شود. ترتیب نمایش/گزارش، ترتیب ثبت است و قفل انتقالی برای شروع خدمت بعدی وجود ندارد.
- تحویل پرونده عملیاتی صریح باقی می‌ماند؛ تمام‌شدن خدمت‌ها می‌تواند آن را آمادهٔ تحویل کند، نه اینکه بدون ثبت تحویل، وضعیت delivered بسازد. تغییر وضعیت خدمت نیز باید از مسیر دامنهٔ موجود، همراه با event و optimistic concurrency انجام شود.
- یکپارچگی کار اجرایی و صورتحساب در API/UX با رابطهٔ شفاف بین `CaseService` و `CaseItem` پیاده می‌شود. جمع صورتحساب فقط از ردیف‌های فروش معتبر انجام شود؛ قیمت مرجعِ خدمت و ردیف‌های اجرت/کالا هم‌زمان مبلغ فاکتور را دوباره نسازند.
- محاسبهٔ دستمزد/استحقاق، احراز مجوزها و فیلتر گزارش مالی در همان مرزهای موجود دامنه/API بماند؛ کد UI منبع حقیقت مبلغ یا دسترسی نباشد. تاریخچهٔ grant و settlement مالی بازنویسی یا حذف نشود.
- اگر نگاشت وضعیت‌های خدمت به وضعیت خلاصهٔ پرونده از مدل فعلی به‌طور یکتا قابل تعیین نیست، پیش از تغییر کد جدول نگاشت را در گزارش Cursor مستند کند و از افزودن وضعیت تجاری جدید بدون مصوبه خودداری کند.

شرح مدل دامنه و معیارهای پذیرش: [سند ۰۳](03-domain-model.md) و [سند ۴۰](40-unified-work-item-and-invoice-line-design-fa.md). این نوشته هدف مصوب را بیان می‌کند؛ به معنای وجود API، UI، migration یا deployment کامل نیست.
