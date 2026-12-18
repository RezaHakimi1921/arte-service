import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { ApiError, api, apiBlob } from "./api";
import { useFeedback } from "./feedback";
import { VEHICLE_KINDS } from "./vehicles";
import { KIND_NAMES, jalaliDate, licenseHeadline, type LicenseStatus } from "./license";
import { ROLE_NAMES } from "./labels";
import { BottomSheet, SelectField, SelectSheet, SheetOption } from "./sheet";
import { AdminSmsPage, BranchSms } from "./smsAdmin";
import { AdminSmsSendLogPage } from "./smsSendLogAdmin";
import { Field, MobileInput, NumberInput, formatNumber, toLatinDigits } from "./ui";
import { Skeleton } from "./design";
import { BUSINESS_TYPE_OPTIONS, businessTypeLabel } from "./serviceCatalog";
import { BusinessTypeCards } from "./services";

type Plan = { id: string; name: string; months: number; priceRials: number; isActive: boolean; sortOrder: number };
type LicenseProductRow = { id: string; code: string; nameFa: string; monthlyPriceRials: number; isActive: boolean; sortOrder: number };
type LicensePackageRow = {
  id: string; name: string; months: number; listPriceRials: number; finalPriceRials: number;
  discountPercent: number; showOnSite: boolean; isActiveForPurchase: boolean; sortOrder: number; productKey: string;
  products: { productId: string; code: string; nameFa: string; monthlyPriceRials: number }[];
};
type ComparisonAdminRow = {
  id: string; title: string; sortOrder: number; isActive: boolean;
  freeValue: string; coreValue: string; fullValue: string;
};
const PACKAGE_MONTHS = [1, 3, 6, 9, 12];
const FEATURE_LABELS: Record<string, string> = { core: "پایه", media_survey: "رسانه و نظرسنجی" };
type BusinessRow = {
  id: string; name: string; phone: string | null; createdAt: string; isActive: boolean; brand?: string | null; mine?: boolean;
  owner: { displayName: string | null; mobile: string } | null; staff: number; cases: number; lastCaseAt: string | null;
  smsParts?: number; smsValueRial?: number;
  excludeFromStats?: boolean;
  foundingAt?: string | null;
  acquisitionSource?: string | null;
  acquisitionOther?: string | null;
  utmSource?: string | null;
  utmMedium?: string | null;
  utmCampaign?: string | null;
  referrerHost?: string | null;
  license: LicenseStatus;
};
type SmsAdminPending = { pendingChargeRequests?: number; pendingTemplateRequests?: number };
type BusinessDetail = {
  id: string; name: string; phone: string | null; address: string | null; createdAt: string; isActive: boolean;
  deactivatedReason: string | null; status: LicenseStatus; surveyEnabled: boolean; businessType: string; otherActivityText?: string | null; vehicleKinds: string[]; brandId: string | null; brand: string | null; mine: boolean;
  excludeFromStats?: boolean;
  acquisitionSource?: string | null;
  acquisitionOther?: string | null;
  utmSource?: string | null;
  utmMedium?: string | null;
  utmCampaign?: string | null;
  referrerHost?: string | null;
  foundingAt?: string | null;
  festivalFreeMonths?: number | null;
  festivalDiscountPercent?: number | null;
  festivalDiscountUntil?: string | null;
  festivalDiscountUnlimited?: boolean;
  licenses: { id: string; kind: string; startsAt: string; endsAt: string; priceRials: number; note: string | null; createdAt: string; revoked: boolean; plan: string | null }[];
  members: { role: string; isActive: boolean; displayName: string | null; mobile: string; lastLoginAt: string | null }[];
};

const ACQUISITION_LABELS: Record<string, string> = {
  instagram: "اینستاگرام",
  friend: "دوست یا همکار",
  google: "جستجوی گوگل",
  sms: "پیامک",
  in_person: "مراجعهٔ حضوری",
  other: "سایر",
};

/**
 * Into a branch's app (the admin is a member there): the main site opens straight in that branch
 * (sign-in first if needed). From adminservice.* that is the service.* site; in development, the same origin.
 */
async function enterBranch(id: string) {
  // Not a member: Arte support access is opened first (full access, recorded in the audit log).
  await api(`/api/v1/admin/businesses/${id}/support`, { method: "POST" });
  const main = location.hostname.startsWith("adminservice.") ? location.origin.replace("//adminservice.", "//service.") : location.origin;
  location.href = `${main}/?branch=${id}`;
}

/** «ورود به شعبه» (a member there) or «ورود پشتیبانی» (Arte support access), with a busy state and errors. */
function EnterButton({ id, mine, wide }: { id: string; mine: boolean; wide?: boolean }) {
  const { notify } = useFeedback();
  const [busy, setBusy] = useState(false);
  return (
    <button type="button" className={wide ? "block secondary" : "admin-enter"} disabled={busy} aria-busy={busy}
      onClick={async () => {
        setBusy(true);
        try { await enterBranch(id); } catch (err) { notify(errorText(err), "error"); setBusy(false); }
      }}>
      {busy ? "در حال ورود…" : mine ? "ورود به شعبه" : "ورود پشتیبانی"}
    </button>
  );
}

const toman = (rials: number) => `${formatNumber(Math.round(rials / 10))} تومان`;
const errorText = (e: unknown) => (e instanceof ApiError ? e.message : "خطا در ارتباط با سرور");

type Filter = "all" | "trial" | "paying" | "expiring" | "expired" | "inactive";
const FILTERS: { key: Filter; label: string; match: (b: BusinessRow) => boolean }[] = [
  { key: "all", label: "همه", match: () => true },
  { key: "trial", label: "دوره‌ی رایگان", match: (b) => b.isActive && b.license.kind === "trial" && b.license.state !== "expired" },
  { key: "paying", label: "مشترک", match: (b) => b.isActive && b.license.kind !== "trial" && b.license.state !== "expired" },
  { key: "expiring", label: "رو به پایان", match: (b) => b.isActive && b.license.state === "expiring" },
  { key: "expired", label: "تمام‌شده", match: (b) => b.isActive && b.license.state === "expired" },
  { key: "inactive", label: "غیرفعال", match: (b) => !b.isActive },
];

function StatusChip({ b }: { b: Pick<BusinessRow, "isActive" | "license"> }) {
  if (!b.isActive) return <span className="status-chip danger">غیرفعال</span>;
  const tone = b.license.state === "expired" ? "danger" : b.license.state === "expiring" ? "warning" : "ok";
  return <span className={`status-chip ${tone}`}>{licenseHeadline(b.license)}</span>;
}

function AdminPage({ title, back, onBack, children }: { title: string; back: string; onBack?: () => void; children: React.ReactNode }) {
  return (
    <section className="admin">
      {onBack && <button className="link back" onClick={onBack}>→ {back}</button>}
      <h2>{title}</h2>
      {children}
    </section>
  );
}

/** Platform admin panel: every business (branch), its subscription and switch, and the price list. */
export function AdminPanel({ onBack }: { onBack?: () => void }) {
  const [view, setView] = useState<{ page: "list" } | { page: "business"; id: string } | { page: "plans" } | { page: "license-catalog" } | { page: "survey" } | { page: "catalog" } | { page: "brands" } | { page: "sms"; openCharges?: boolean } | { page: "sms-logs" } | { page: "platform" } | { page: "festival" } | { page: "site-events" } | { page: "license-orders" } | { page: "type-requests" }>({ page: "list" });
  useEffect(() => { window.scrollTo(0, 0); }, [view]);
  if (view.page === "business") return <AdminBusiness id={view.id} onBack={() => setView({ page: "list" })} />;
  if (view.page === "license-catalog") return <AdminLicenseCatalog onBack={() => setView({ page: "list" })} onLegacyPlans={() => setView({ page: "plans" })} />;
  if (view.page === "plans") return <AdminPlans onBack={() => setView({ page: "license-catalog" })} />;
  if (view.page === "brands") return <AdminBrands onBack={() => setView({ page: "list" })} onOpen={(id) => setView({ page: "business", id })} />;
  if (view.page === "sms") return <AdminSmsPage onBack={() => setView({ page: "list" })} onOpen={(id) => setView({ page: "business", id })}
    onOpenLogs={() => setView({ page: "sms-logs" })} openChargesOnMount={view.openCharges} />;
  if (view.page === "sms-logs") return <AdminSmsSendLogPage onBack={() => setView({ page: "sms" })} />;
  if (view.page === "catalog") return <AdminStandardCatalog onBack={() => setView({ page: "list" })} />;
  if (view.page === "platform") return <AdminPlatformSettings onBack={() => setView({ page: "list" })} />;
  if (view.page === "festival") return <AdminFestival onBack={() => setView({ page: "list" })} />;
  if (view.page === "site-events") return <AdminSiteEvents onBack={() => setView({ page: "list" })} />;
  if (view.page === "license-orders") return <AdminLicenseOrders onBack={() => setView({ page: "list" })} onOpen={(id) => setView({ page: "business", id })} />;
  if (view.page === "type-requests") return <AdminTypeRequests onBack={() => setView({ page: "list" })} onOpen={(id) => setView({ page: "business", id })} />;
  if (view.page === "survey")
    return (
      <AdminPage title="سؤال‌های نظرسنجی" back="فهرست" onBack={() => setView({ page: "list" })}>
        <p className="muted small">این سؤال‌ها از مشتری‌های همه‌ی کسب‌وکارهایی که امکان نظرسنجی دارند پرسیده می‌شود. هر سؤال ۱ تا ۵ ستاره است.</p>
        <SurveyQuestions />
      </AdminPage>
    );
  return <AdminList onBack={onBack} onOpen={(id) => setView({ page: "business", id })} onLicenseCatalog={() => setView({ page: "license-catalog" })} onSurvey={() => setView({ page: "survey" })}
    onCatalog={() => setView({ page: "catalog" })} onSms={() => setView({ page: "sms" })} onSmsCharges={() => setView({ page: "sms", openCharges: true })}
    onSmsLogs={() => setView({ page: "sms-logs" })} onBrands={() => setView({ page: "brands" })}
    onPlatform={() => setView({ page: "platform" })} onFestival={() => setView({ page: "festival" })} onSiteEvents={() => setView({ page: "site-events" })}
    onLicenseOrders={() => setView({ page: "license-orders" })}
    onTypeRequests={() => setView({ page: "type-requests" })} />;
}

function AdminMenuBadge({ count }: { count: number }) {
  if (count <= 0) return null;
  return <span className="admin-menu-badge font-num" aria-label={`${count} در انتظار`}>{formatNumber(count)}</span>;
}

function AdminList({ onBack, onOpen, onLicenseCatalog, onSurvey, onCatalog, onSms, onSmsCharges, onSmsLogs, onBrands, onPlatform, onFestival, onSiteEvents, onLicenseOrders, onTypeRequests }: {
  onBack?: () => void; onOpen: (id: string) => void; onLicenseCatalog: () => void; onSurvey: () => void; onCatalog: () => void;
  onSms: () => void; onSmsCharges: () => void; onSmsLogs: () => void; onBrands: () => void;
  onPlatform: () => void; onFestival: () => void; onSiteEvents: () => void; onLicenseOrders: () => void; onTypeRequests: () => void;
}) {
  const [q, setQ] = useState("");
  const [filter, setFilter] = useState<Filter>("all");
  const [acqFilter, setAcqFilter] = useState<string>("");
  const [statsFilter, setStatsFilter] = useState<"all" | "in" | "out">("all");
  const [rows, setRows] = useState<BusinessRow[] | null>(null);
  const [smsPending, setSmsPending] = useState<SmsAdminPending | null>(null);
  const [typePending, setTypePending] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [page, setPage] = useState(0);
  const pageSize = 20;

  useEffect(() => {
    const t = window.setTimeout(() => {
      const p = new URLSearchParams();
      if (q.trim()) p.set("q", q.trim());
      if (acqFilter) p.set("acquisitionSource", acqFilter);
      if (statsFilter === "out") p.set("excludeFromStats", "true");
      if (statsFilter === "in") p.set("excludeFromStats", "false");
      const qs = p.toString();
      api<BusinessRow[]>(`/api/v1/admin/businesses${qs ? `?${qs}` : ""}`)
        .then((r) => { setRows(r); setError(null); }).catch((e) => setError(errorText(e)));
    }, 250);
    return () => window.clearTimeout(t);
  }, [q, acqFilter, statsFilter]);

  useEffect(() => {
    api<SmsAdminPending>("/api/v1/admin/sms")
      .then((d) => setSmsPending(d))
      .catch(() => setSmsPending(null));
    api<{ id: string }[]>("/api/v1/admin/type-requests")
      .then((r) => setTypePending(r.length))
      .catch(() => setTypePending(0));
  }, []);

  useEffect(() => { setPage(0); }, [q, filter, acqFilter, statsFilter]);

  const match = FILTERS.find((f) => f.key === filter)!.match;
  const shown = rows?.filter(match).sort((a, b) => {
    if (a.isActive !== b.isActive) return a.isActive ? -1 : 1;
    return new Date(b.createdAt).getTime() - new Date(a.createdAt).getTime();
  }) ?? [];
  const pageCount = Math.max(1, Math.ceil(shown.length / pageSize));
  const safePage = Math.min(page, pageCount - 1);
  const pageRows = shown.slice(safePage * pageSize, safePage * pageSize + pageSize);
  const pendingCharges = smsPending?.pendingChargeRequests ?? 0;
  const pendingTemplates = smsPending?.pendingTemplateRequests ?? 0;
  const pendingSmsAll = pendingCharges + pendingTemplates;
  return (
    <AdminPage title={onBack ? "پنل مدیریت آرته" : "کسب‌وکارها"} back="تنظیمات" onBack={onBack}>
      {onBack && (
        <p className="muted small">
          نسخه‌ی کامل برای کامپیوتر: <a href="https://adminservice.artepersia.com" target="_blank" rel="noopener">adminservice.artepersia.com</a>
        </p>
      )}
      <div className="admin-tools">
        <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="نام تعمیرگاه، نام یا موبایل مالک" aria-label="جستجوی کسب‌وکار" />
        <button onClick={onBrands}>برندها و شعب</button>
        <button onClick={onLicenseCatalog}>محصولات و پکیج‌ها</button>
        <button type="button" onClick={onLicenseOrders}>سفارش‌های اشتراک</button>
        <button type="button" onClick={onPlatform}>تنظیمات پلتفرم</button>
        <button type="button" onClick={onFestival}>جشنواره</button>
        <button type="button" onClick={onSiteEvents}>قیف بازدید سایت</button>
        <button type="button" className="admin-menu-row" onClick={onTypeRequests}>
          درخواست تغییر نوع
          <AdminMenuBadge count={typePending} />
        </button>
        <button onClick={onSurvey}>سؤال‌های نظرسنجی</button>
        <button onClick={onCatalog}>کالا و خدمات پرمصرف</button>
        <button type="button" className="admin-menu-row" onClick={onSms}>
          پیامک و شارژ
          <AdminMenuBadge count={pendingSmsAll} />
        </button>
        <button type="button" className="admin-menu-row" onClick={onSmsCharges}>
          درخواست‌های شارژ
          <AdminMenuBadge count={pendingCharges} />
        </button>
        <button type="button" onClick={onSmsLogs}>لاگ پیامک</button>
      </div>
      <div className="chips" role="tablist" aria-label="وضعیت">
        {FILTERS.map((f) => (
          <button key={f.key} role="tab" aria-selected={filter === f.key} className={`chip-button${filter === f.key ? " active" : ""}`} onClick={() => setFilter(f.key)}>
            {f.label}{rows && <span className="count font-num"> {formatNumber(rows.filter(f.match).length)}</span>}
          </button>
        ))}
      </div>
      <div className="chips" role="tablist" aria-label="کانال آشنایی">
        <button type="button" role="tab" aria-selected={!acqFilter} className={`chip-button${!acqFilter ? " active" : ""}`} onClick={() => setAcqFilter("")}>همه کانال‌ها</button>
        {Object.entries(ACQUISITION_LABELS).map(([key, label]) => (
          <button key={key} type="button" role="tab" aria-selected={acqFilter === key} className={`chip-button${acqFilter === key ? " active" : ""}`} onClick={() => setAcqFilter(key)}>{label}</button>
        ))}
      </div>
      <div className="chips" role="tablist" aria-label="آمار پلتفرم">
        <button type="button" role="tab" aria-selected={statsFilter === "all"} className={`chip-button${statsFilter === "all" ? " active" : ""}`} onClick={() => setStatsFilter("all")}>همه (آمار)</button>
        <button type="button" role="tab" aria-selected={statsFilter === "in"} className={`chip-button${statsFilter === "in" ? " active" : ""}`} onClick={() => setStatsFilter("in")}>داخل آمار</button>
        <button type="button" role="tab" aria-selected={statsFilter === "out"} className={`chip-button${statsFilter === "out" ? " active" : ""}`} onClick={() => setStatsFilter("out")}>خارج از آمار</button>
      </div>
      {error && <p className="error" role="alert">{error}</p>}
      {!rows && !error && <Skeleton />}
      {rows && shown.length === 0 && <p className="muted">کسب‌وکاری با این شرایط نیست.</p>}
      {shown.length > pageSize && (
        <div className="pager row-between" aria-label="صفحه‌بندی کسب‌وکارها">
          <button type="button" className="secondary" disabled={safePage <= 0} onClick={() => setPage((p) => Math.max(0, p - 1))}>قبلی</button>
          <span className="muted small font-num">{formatNumber(safePage + 1)} / {formatNumber(pageCount)}</span>
          <button type="button" className="secondary" disabled={safePage >= pageCount - 1} onClick={() => setPage((p) => p + 1)}>بعدی</button>
        </div>
      )}
      <div className="settings-list">
        {pageRows.map((b) => (
          <div key={b.id} className="admin-row-wrap">
          <button type="button" className="settings-row admin-row" onClick={() => onOpen(b.id)}>
            <span className="settings-row-text admin-cells">
              <span className="admin-row-top"><strong>{b.name}</strong>{b.brand && <span className="badge">{b.brand}</span>}{b.foundingAt && <span className="badge">جشنواره</span>}{b.excludeFromStats && <span className="badge">خارج از آمار</span>}<StatusChip b={b} /></span>
              <span className="muted small admin-cell-owner">
                {b.owner?.displayName ?? "بی‌نام"} · <span dir="ltr" className="font-num">{b.owner?.mobile}</span>
                {b.acquisitionSource && <> · {ACQUISITION_LABELS[b.acquisitionSource] ?? b.acquisitionSource}{b.acquisitionSource === "other" && b.acquisitionOther ? ` (${b.acquisitionOther})` : ""}</>}
              </span>
              <span className="muted small admin-cell-usage">
                {b.license.state === "expired"
                  ? "بدون اشتراک"
                  : b.license.onCaseTrial || (b.license.kind === "trial" && b.license.freeCasesLimit != null)
                    ? `${formatNumber(b.license.freeCasesLeft ?? 0)} پرونده رایگان مانده`
                    : `${formatNumber(b.license.daysLeft)} روز مانده`}
                {" · "}{formatNumber(b.cases)} پرونده · {formatNumber(b.staff)} نفر
                {b.lastCaseAt && <> · آخرین پذیرش {jalaliDate.format(new Date(b.lastCaseAt))}</>}
                {typeof b.smsParts === "number" && (
                  <> · شارژ: <span className="font-num">{formatNumber(Math.round((b.smsValueRial ?? 0) / 10))}</span> تومان
                    {" · "}<span className="font-num">{formatNumber(b.smsParts)}</span> پارت پیامک
                  </>
                )}
              </span>
            </span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
          <EnterButton id={b.id} mine={!!b.mine} />
          </div>
        ))}
      </div>
    </AdminPage>
  );
}

function AdminBusiness({ id, onBack }: { id: string; onBack: () => void }) {
  const { notify } = useFeedback();
  const [b, setB] = useState<BusinessDetail | null>(null);
  const [packages, setPackages] = useState<LicensePackageRow[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [sheet, setSheet] = useState<null | "grant" | "deactivate" | "set-type" | { revoke: string }>(null);
  const [busy, setBusy] = useState(false);
  const [reason, setReason] = useState("");
  const [typeForm, setTypeForm] = useState({ type: "", other: "", reason: "" });

  const load = useCallback(async () => {
    try {
      const [detail, pkgs] = await Promise.all([
        api<BusinessDetail>(`/api/v1/admin/businesses/${id}`),
        api<LicensePackageRow[]>("/api/v1/admin/license-packages"),
      ]);
      setB(detail);
      setPackages(pkgs.filter((x) => x.isActiveForPurchase));
    } catch (e) {
      setError(errorText(e));
    }
  }, [id]);
  useEffect(() => { load(); }, [load]);

  async function run(work: () => Promise<unknown>, done: string) {
    setBusy(true);
    try {
      await work();
      notify(done);
      setSheet(null);
      await load();
    } catch (e) {
      notify(errorText(e), "error");
    } finally {
      setBusy(false);
    }
  }

  if (error) return <AdminPage title="کسب‌وکار" back="فهرست" onBack={onBack}><p className="error" role="alert">{error}</p></AdminPage>;
  if (!b) return <Skeleton />;
  const owner = b.members.find((m) => m.role === "owner");
  return (
    <AdminPage title={b.name} back="فهرست" onBack={onBack}>
      <div className={`card license-status ${b.isActive ? b.status.state : "expired"}`}>
        <StatusChip b={{ isActive: b.isActive, license: b.status }} />
        {b.status.state !== "expired" && b.status.endsAt && (
          <p className="license-days">
            <strong className="font-num">{formatNumber(b.status.daysLeft)}</strong> روز مانده
            <span className="muted"> · تا {jalaliDate.format(new Date(b.status.endsAt))}</span>
          </p>
        )}
        {!b.isActive && b.deactivatedReason && <p className="muted small">دلیل: {b.deactivatedReason}</p>}
        <button className="primary block" onClick={() => setSheet("grant")}>ثبت اشتراک یا هدیه</button>
        <EnterButton id={id} mine={b.mine} wide />
      </div>

      <div className="card admin-facts">
        <p><span className="muted">مالک:</span> {owner?.displayName ?? "بی‌نام"} · <a href={`tel:${owner?.mobile}`} dir="ltr" className="font-num">{owner?.mobile}</a></p>
        {b.phone && <p><span className="muted">تلفن:</span> <span dir="ltr" className="font-num">{b.phone}</span></p>}
        <p><span className="muted">ثبت‌نام:</span> {jalaliDate.format(new Date(b.createdAt))}</p>
        {b.acquisitionSource && (
          <p><span className="muted">کانال آشنایی:</span> {ACQUISITION_LABELS[b.acquisitionSource] ?? b.acquisitionSource}{b.acquisitionSource === "other" && b.acquisitionOther ? ` — ${b.acquisitionOther}` : ""}</p>
        )}
        {b.foundingAt && (
          <p><span className="muted">جشنواره:</span> {formatNumber(b.festivalFreeMonths ?? 0)} ماه رایگان
            {b.festivalDiscountPercent != null && <> · {formatNumber(b.festivalDiscountPercent)}٪ تخفیف</>}
            {b.festivalDiscountUnlimited ? " · بدون پایان" : b.festivalDiscountUntil ? ` · تا ${jalaliDate.format(new Date(b.festivalDiscountUntil))}` : ""}
          </p>
        )}
        {(b.utmSource || b.utmMedium || b.utmCampaign || b.referrerHost) && (
          <p className="muted small" dir="ltr">
            {[b.utmSource && `utm_source=${b.utmSource}`, b.utmMedium && `utm_medium=${b.utmMedium}`, b.utmCampaign && `utm_campaign=${b.utmCampaign}`, b.referrerHost && `ref=${b.referrerHost}`].filter(Boolean).join(" · ")}
          </p>
        )}
        <label className="setting-row">
          <span><strong>شعبه فعال است</strong><span className="muted small">خاموش: هیچ‌کس نمی‌تواند وارد این شعبه شود؛ اطلاعات می‌ماند.</span></span>
          <input type="checkbox" role="switch" className="switch" checked={b.isActive} disabled={busy}
            onChange={(e) => e.target.checked
              ? run(() => api(`/api/v1/admin/businesses/${id}`, { method: "PATCH", body: { isActive: true } }), "شعبه فعال شد")
              : (setReason(""), setSheet("deactivate"))} />
        </label>
        <label className="setting-row">
          <span><strong>خارج از آمار پلتفرم</strong><span className="muted small">روشن: در ظرفیت جشنواره و آمار پایش/تحلیل حساب نمی‌شود.</span></span>
          <input type="checkbox" role="switch" className="switch" checked={!!b.excludeFromStats} disabled={busy}
            onChange={(e) => run(() => api(`/api/v1/admin/businesses/${id}`, { method: "PATCH", body: { excludeFromStats: e.target.checked } }),
              e.target.checked ? "از آمار خارج شد" : "داخل آمار قرار گرفت")} />
        </label>
      </div>

      <h3>نوع کسب‌وکار</h3>
      <div className="card admin-facts">
        <p><strong>{businessTypeLabel(b.businessType)}</strong>
          {b.businessType === "other" && b.otherActivityText ? ` — ${b.otherActivityText}` : ""}
        </p>
        <p className="muted small">تغییر مستقیم نوع، خدمات خارج از حوزه‌های تازه را از پروفایل برمی‌دارد و درخواست در انتظار را می‌بندد.</p>
        <button type="button" className="secondary" disabled={busy}
          onClick={() => { setTypeForm({ type: b.businessType, other: b.otherActivityText ?? "", reason: "" }); setSheet("set-type"); }}>
          تغییر نوع
        </button>
      </div>

      <h3>وسایل قابل پذیرش</h3>
      <div className="card admin-facts">
        <p className="muted small">چند نوع را می‌شود انتخاب کرد. اگر فقط یک نوع باشد (مثلاً موتورسیکلت)، در پذیرش دیگر انتخاب نوع وسیله نشان داده نمی‌شود.</p>
        <div className="chips" role="group" aria-label="وسایل قابل پذیرش">
          {VEHICLE_KINDS.map((k) => {
            const on = b.vehicleKinds.includes(k.key);
            return (
              <button type="button" key={k.key} className={`chip-button${on ? " active" : ""}`} aria-pressed={on} disabled={busy || (on && b.vehicleKinds.length === 1)}
                onClick={() => run(() => api(`/api/v1/admin/businesses/${id}`, { method: "PATCH", body: { vehicleKinds: on ? b.vehicleKinds.filter((x) => x !== k.key) : [...b.vehicleKinds, k.key] } }), "وسایل ذخیره شد")}>
                {k.label}
              </button>
            );
          })}
        </div>
      </div>

      <h3>برند</h3>
      <BrandPicker businessId={id} brandId={b.brandId} brandName={b.brand} onChanged={load} />

      <h3>نظرسنجی مشتری (امکان جدا)</h3>
      <div className="card admin-facts">
        <label className="setting-row">
          <span><strong>نظرسنجی رضایت مشتری</strong><span className="muted small">روشن: بعد از تحویل برای مشتری پیامک نظرسنجی می‌رود و نتیجه در پنل کسب‌وکار دیده می‌شود.</span></span>
          <input type="checkbox" role="switch" className="switch" checked={b.surveyEnabled} disabled={busy}
            onChange={(e) => run(() => api(`/api/v1/admin/businesses/${id}`, { method: "PATCH", body: { surveyEnabled: e.target.checked } }),
              e.target.checked ? "نظرسنجی فعال شد" : "نظرسنجی خاموش شد")} />
        </label>
        {b.surveyEnabled && (
          <>
            <p className="muted small">سؤال‌های اضافه فقط برای همین کسب‌وکار (بعد از سؤال‌های عمومی پرسیده می‌شوند):</p>
            <SurveyQuestions tenantId={id} />
          </>
        )}
      </div>

      <BusinessActivity id={id} />

      <h3>سابقه‌ی اشتراک</h3>
      <div className="settings-list">
        {b.licenses.map((l) => (
          <div key={l.id} className={`settings-row static${l.revoked ? " inactive" : ""}`}>
            <span className="settings-row-text">
              <span>{l.plan ?? KIND_NAMES[l.kind] ?? l.kind}{l.revoked && " (لغو شده)"}</span>
              <span className="muted small">{jalaliDate.format(new Date(l.startsAt))} تا {jalaliDate.format(new Date(l.endsAt))}{l.priceRials > 0 && ` · ${toman(l.priceRials)}`}</span>
              {l.note && <span className="muted small">{l.note}</span>}
            </span>
            {!l.revoked && <button className="link" onClick={() => setSheet({ revoke: l.id })}>لغو</button>}
          </div>
        ))}
      </div>

      <h3>همکاران</h3>
      <BranchSms id={id} />

      <div className="settings-list">
        {b.members.map((m) => (
          <div key={m.mobile} className={`settings-row static${m.isActive ? "" : " inactive"}`}>
            <span className="settings-row-text">
              <span>{m.displayName ?? "بی‌نام"} <span className="muted small">· {ROLE_NAMES[m.role] ?? m.role}</span></span>
              <span className="muted small"><span dir="ltr" className="font-num">{m.mobile}</span>{m.lastLoginAt && ` · آخرین ورود ${jalaliDate.format(new Date(m.lastLoginAt))}`}</span>
            </span>
          </div>
        ))}
      </div>

      <GrantSheet open={sheet === "grant"} packages={packages} currentEnd={b.status.state === "expired" ? null : b.status.endsAt} busy={busy}
        onClose={() => setSheet(null)}
        onGrant={(form) => run(() => api(`/api/v1/admin/businesses/${id}/licenses`, { body: form }), "اشتراک ثبت شد")} />

      <BottomSheet open={sheet === "deactivate"} title="غیرفعال کردن شعبه" onClose={() => setSheet(null)}>
        <p>هیچ‌کدام از کاربران {b.name} تا فعال‌سازی دوباره نمی‌توانند کار کنند. اطلاعات پاک نمی‌شود.</p>
        <Field label="دلیل (برای سابقه)">
          <input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={300} />
        </Field>
        <SheetOption label={busy ? "در حال ذخیره…" : "بله، غیرفعال شود"} tone="danger" disabled={busy}
          onClick={() => run(() => api(`/api/v1/admin/businesses/${id}`, { method: "PATCH", body: { isActive: false, reason } }), "شعبه غیرفعال شد")} />
      </BottomSheet>

      <BottomSheet open={typeof sheet === "object" && sheet !== null} title="لغو اشتراک" onClose={() => setSheet(null)}>
        <p>این دوره از اعتبار شعبه کم می‌شود (برای ثبت اشتباه). در سابقه با برچسب «لغو شده» می‌ماند.</p>
        <SheetOption label={busy ? "در حال لغو…" : "بله، لغو شود"} tone="danger" disabled={busy}
          onClick={() => typeof sheet === "object" && sheet && run(() => api(`/api/v1/admin/licenses/${sheet.revoke}`, { method: "DELETE" }), "اشتراک لغو شد")} />
      </BottomSheet>

      <BottomSheet open={sheet === "set-type"} title="تغییر نوع کسب‌وکار" onClose={() => setSheet(null)}>
        <form onSubmit={(e) => {
          e.preventDefault();
          if (!typeForm.type) return;
          if (typeForm.type === "other" && typeForm.other.trim().length < 2) {
            notify("چه کاری انجام می‌دهند را بنویسید.", "error");
            return;
          }
          void run(() => api(`/api/v1/admin/tenants/${id}/business-type`, {
            method: "PUT",
            body: {
              businessType: typeForm.type,
              otherActivityText: typeForm.type === "other" ? typeForm.other.trim() : undefined,
              reason: typeForm.reason.trim() || undefined,
            },
          }), "نوع ذخیره شد");
        }} noValidate>
          <BusinessTypeCards value={typeForm.type} onChange={(k) => setTypeForm({ ...typeForm, type: k })} />
          {typeForm.type === "other" && (
            <Field label="چه کاری انجام می‌دهند؟">
              <input value={typeForm.other} onChange={(e) => setTypeForm({ ...typeForm, other: e.target.value })} maxLength={80} />
            </Field>
          )}
          <Field label="دلیل (برای سابقه)">
            <input value={typeForm.reason} onChange={(e) => setTypeForm({ ...typeForm, reason: e.target.value })} maxLength={200} />
          </Field>
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیرهٔ نوع"}</button>
        </form>
      </BottomSheet>
    </AdminPage>
  );
}

type TypeRequestRow = {
  id: string; tenantId: string; tenantName: string; fromType: string; toType: string;
  note: string | null; otherActivityText?: string | null; status: string; createdAt: string;
};

function AdminTypeRequests({ onBack, onOpen }: { onBack: () => void; onOpen: (id: string) => void }) {
  const { notify } = useFeedback();
  const [rows, setRows] = useState<TypeRequestRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [rejectFor, setRejectFor] = useState<TypeRequestRow | null>(null);
  const [rejectNote, setRejectNote] = useState("");

  const load = useCallback(() => {
    api<TypeRequestRow[]>("/api/v1/admin/type-requests")
      .then((r) => { setRows(r); setError(null); })
      .catch((e) => setError(errorText(e)));
  }, []);
  useEffect(() => { load(); }, [load]);

  async function approve(row: TypeRequestRow) {
    setBusyId(row.id);
    try {
      await api(`/api/v1/admin/type-requests/${row.id}/approve`, { method: "POST", body: {} });
      notify("تأیید شد");
      load();
    } catch (e) {
      notify(errorText(e), "error");
    } finally {
      setBusyId(null);
    }
  }

  async function reject() {
    if (!rejectFor) return;
    if (rejectNote.trim().length < 1) {
      notify("دلیل رد را بنویسید.", "error");
      return;
    }
    setBusyId(rejectFor.id);
    try {
      await api(`/api/v1/admin/type-requests/${rejectFor.id}/reject`, {
        method: "POST", body: { decisionNote: rejectNote.trim() },
      });
      notify("رد شد");
      setRejectFor(null);
      setRejectNote("");
      load();
    } catch (e) {
      notify(errorText(e), "error");
    } finally {
      setBusyId(null);
    }
  }

  return (
    <AdminPage title="درخواست تغییر نوع" back="فهرست" onBack={onBack}>
      <p className="muted small">درخواست‌های در انتظار مالکان شعبه‌ها برای تغییر نوع کسب‌وکار.</p>
      {error && <p className="error" role="alert">{error}</p>}
      {!rows ? <Skeleton /> : rows.length === 0 ? (
        <p className="muted">درخواستی در انتظار نیست.</p>
      ) : (
        <div className="settings-list">
          {rows.map((r) => (
            <div key={r.id} className="settings-row static">
              <span className="settings-row-text">
                <button type="button" className="link" onClick={() => onOpen(r.tenantId)}>{r.tenantName}</button>
                <span className="muted small">
                  {businessTypeLabel(r.fromType)} → {businessTypeLabel(r.toType)}
                  {r.toType === "other" && r.otherActivityText ? ` (${r.otherActivityText})` : ""}
                  {" · "}{jalaliDate.format(new Date(r.createdAt))}
                </span>
                {r.note && <span className="muted small">{r.note}</span>}
              </span>
              <span className="row-actions">
                <button type="button" className="link" disabled={busyId === r.id} aria-busy={busyId === r.id}
                  onClick={() => { void approve(r); }}>تأیید</button>
                <button type="button" className="link danger" disabled={busyId === r.id}
                  onClick={() => { setRejectFor(r); setRejectNote(""); }}>رد</button>
              </span>
            </div>
          ))}
        </div>
      )}
      <BottomSheet open={!!rejectFor} title="رد درخواست" onClose={() => setRejectFor(null)}>
        <Field label="دلیل رد">
          <input value={rejectNote} onChange={(e) => setRejectNote(e.target.value)} maxLength={200} />
        </Field>
        <SheetOption label={busyId ? "در حال رد…" : "رد درخواست"} tone="danger" disabled={!!busyId}
          onClick={() => { void reject(); }} />
      </BottomSheet>
    </AdminPage>
  );
}

type Activity = {
  customers: number; cases: number; openCases: number; delivered: number; casesLast30Days: number;
  receivedLast30DaysRials: number; receivablesRials: number;
  recent: { number: number; customer: string | null; vehicle: string | null; stage: string; openedAt: string }[];
};

/** How the business uses Arte: a few numbers and its latest cases (read-only, sample data excluded). */
function BusinessActivity({ id }: { id: string }) {
  const [a, setA] = useState<Activity | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    api<Activity>(`/api/v1/admin/businesses/${id}/activity`).then(setA).catch((e) => setError(errorText(e)));
  }, [id]);
  if (error) return <p className="error" role="alert">{error}</p>;
  if (!a) return <Skeleton />;
  const tiles: [string, string][] = [
    ["مشتری", formatNumber(a.customers)], ["پرونده", formatNumber(a.cases)], ["باز", formatNumber(a.openCases)],
    ["تحویل‌شده", formatNumber(a.delivered)], ["پذیرش ۳۰ روز اخیر", formatNumber(a.casesLast30Days)],
    ["دریافتی ۳۰ روز", toman(a.receivedLast30DaysRials)], ["طلب از مشتریان", toman(a.receivablesRials)],
  ];
  return (
    <>
      <h3>فعالیت</h3>
      <div className="admin-tiles">
        {tiles.map(([label, value]) => (
          <div key={label} className="admin-tile"><span className="muted small">{label}</span><strong className="font-num">{value}</strong></div>
        ))}
      </div>
      <h3>آخرین پرونده‌ها</h3>
      {a.recent.length === 0 ? <p className="muted">هنوز پرونده‌ی واقعی ثبت نکرده است.</p> : (
        <div className="settings-list">
          {a.recent.map((c) => (
            <div key={c.number} className="settings-row static">
              <span className="settings-row-text">
                <span><span dir="ltr" className="case-code">CASE-{c.number}</span> · {c.vehicle ?? "بدون وسیله"}</span>
                <span className="muted small">{c.customer ?? "بی‌نام"} · {c.stage} · {jalaliDate.format(new Date(c.openedAt))}</span>
              </span>
            </div>
          ))}
        </div>
      )}
    </>
  );
}

/** خرید یا هدیه: هر دو با انتخاب پکیج. رسید اختیاری. */
function GrantSheet({ open, packages, currentEnd, busy, onClose, onGrant }: {
  open: boolean; packages: LicensePackageRow[]; currentEnd: string | null; busy: boolean; onClose: () => void; onGrant: (form: FormData) => void;
}) {
  const [kind, setKind] = useState<"paid" | "gift">("paid");
  const [packageId, setPackageId] = useState<string | null>(null);
  const [pickPackage, setPickPackage] = useState(false);
  const [price, setPrice] = useState("");
  const [note, setNote] = useState("");
  const [receipt, setReceipt] = useState<File | null>(null);
  const [error, setError] = useState<string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!open) return;
    setKind("paid"); setPackageId(null); setPrice(""); setNote(""); setReceipt(null); setError(null);
  }, [open]);

  const pkg = packages.find((p) => p.id === packageId);
  function submit(e: FormEvent) {
    e.preventDefault();
    if (!pkg) { setError("پکیج را انتخاب کنید."); return; }
    const form = new FormData();
    form.append("kind", kind);
    form.append("packageId", pkg.id);
    if (kind === "paid") form.append("priceRials", String(Number(price || 0) * 10));
    if (note.trim()) form.append("note", note.trim());
    if (receipt) form.append("file", receipt);
    onGrant(form);
  }

  return (
    <BottomSheet open={open} title="ثبت اشتراک" onClose={onClose}>
      <form onSubmit={submit} noValidate>
        <div className="segmented wide" role="radiogroup" aria-label="نوع">
          <button type="button" role="radio" aria-checked={kind === "paid"} className={kind === "paid" ? "on" : ""} onClick={() => setKind("paid")}>خرید</button>
          <button type="button" role="radio" aria-checked={kind === "gift"} className={kind === "gift" ? "on" : ""} onClick={() => setKind("gift")}>هدیه</button>
        </div>
        <Field label="پکیج" error={error}>
          <SelectField
            label={pkg ? `${pkg.name} · ${formatNumber(pkg.months)} ماه` + (kind === "paid" ? ` · ${toman(pkg.finalPriceRials)}` : "") : undefined}
            placeholder="انتخاب پکیج"
            invalid={!!error}
            onOpen={() => setPickPackage(true)}
          />
        </Field>
        {kind === "paid" && (
          <Field label="مبلغ دریافتی (برای تخفیف تغییر دهید)">
            <NumberInput value={price} onChange={setPrice} max={11} suffix="تومان" />
          </Field>
        )}
        <Field label="عکس رسید (اختیاری)">
          <input ref={fileRef} type="file" accept="image/jpeg,image/png,image/webp" hidden
            onChange={(e) => { setReceipt(e.target.files?.[0] ?? null); e.target.value = ""; }} />
          <button type="button" className="secondary block" onClick={() => fileRef.current?.click()}>
            {receipt ? "تغییر عکس رسید" : "انتخاب عکس رسید"}
          </button>
          {receipt && <p className="muted small">{receipt.name}</p>}
        </Field>
        <Field label="یادداشت (مثلاً شماره‌ی پیگیری کارت به کارت)">
          <input value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} />
        </Field>
        <p className="hint">{currentEnd ? `از پایان اشتراک فعلی (${jalaliDate.format(new Date(currentEnd))}) اضافه می‌شود.` : "از امروز شروع می‌شود."}</p>
        <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ثبت…" : "ثبت"}</button>
      </form>
      <SelectSheet open={pickPackage} title="پکیج" value={packageId}
        items={packages.map((p) => ({ value: p.id, label: p.name, hint: `${formatNumber(p.months)} ماه · ${toman(p.finalPriceRials)}` }))}
        onClose={() => setPickPackage(false)}
        onSelect={(v) => { setPackageId(v); setPickPackage(false); setError(null); const p = packages.find((x) => x.id === v); if (p) setPrice(String(Math.round(p.finalPriceRials / 10))); }} />
    </BottomSheet>
  );
}

/** Platform catalog: products (fixed feature codes) and packages with list/final price (doc 49 §3). */
function AdminLicenseCatalog({ onBack, onLegacyPlans }: { onBack: () => void; onLegacyPlans: () => void }) {
  const { notify } = useFeedback();
  const [products, setProducts] = useState<LicenseProductRow[] | null>(null);
  const [packages, setPackages] = useState<LicensePackageRow[] | null>(null);
  const [editingProduct, setEditingProduct] = useState<LicenseProductRow | null>(null);
  const [editingPackage, setEditingPackage] = useState<LicensePackageRow | "new" | null>(null);
  const [prodName, setProdName] = useState("");
  const [prodPrice, setProdPrice] = useState("");
  const [prodActive, setProdActive] = useState(true);
  const [pkgName, setPkgName] = useState("");
  const [pkgMonths, setPkgMonths] = useState("1");
  const [pkgFinal, setPkgFinal] = useState("");
  const [pkgDiscount, setPkgDiscount] = useState("");
  const [pkgShowSite, setPkgShowSite] = useState(true);
  const [pkgActive, setPkgActive] = useState(true);
  const [pkgProductIds, setPkgProductIds] = useState<string[]>([]);
  const [comparison, setComparison] = useState<ComparisonAdminRow[] | null>(null);
  const [editingCompare, setEditingCompare] = useState<ComparisonAdminRow | "new" | null>(null);
  const [cmpTitle, setCmpTitle] = useState("");
  const [cmpFree, setCmpFree] = useState("");
  const [cmpCore, setCmpCore] = useState("");
  const [cmpFull, setCmpFull] = useState("");
  const [cmpActive, setCmpActive] = useState(true);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    const [prods, pkgs, cmp] = await Promise.all([
      api<LicenseProductRow[]>("/api/v1/admin/license-products"),
      api<LicensePackageRow[]>("/api/v1/admin/license-packages"),
      api<ComparisonAdminRow[]>("/api/v1/admin/license-comparison"),
    ]);
    setProducts(prods);
    setPackages(pkgs);
    setComparison(cmp);
  }, []);
  useEffect(() => { load().catch(() => { setProducts([]); setPackages([]); setComparison([]); }); }, [load]);

  const activeProducts = (products ?? []).filter((p) => p.isActive);
  const listPriceRials = (() => {
    const months = Number(pkgMonths) || 0;
    const monthly = activeProducts.filter((p) => pkgProductIds.includes(p.id)).reduce((s, p) => s + p.monthlyPriceRials, 0);
    return monthly * months;
  })();

  function openProduct(p: LicenseProductRow) {
    setEditingProduct(p);
    setProdName(p.nameFa);
    setProdPrice(String(Math.round(p.monthlyPriceRials / 10)));
    setProdActive(p.isActive);
    setErrors({});
  }

  function openPackage(row: LicensePackageRow | "new") {
    setEditingPackage(row);
    if (row === "new") {
      const core = activeProducts.find((p) => p.code === "core");
      setPkgName(""); setPkgMonths("1"); setPkgFinal(""); setPkgDiscount("");
      setPkgShowSite(true); setPkgActive(true); setPkgProductIds(core ? [core.id] : []);
    } else {
      setPkgName(row.name); setPkgMonths(String(row.months));
      setPkgFinal(String(Math.round(row.finalPriceRials / 10)));
      setPkgDiscount(row.discountPercent > 0 ? String(row.discountPercent) : "");
      setPkgShowSite(row.showOnSite); setPkgActive(row.isActiveForPurchase);
      setPkgProductIds(row.products.map((p) => p.productId));
    }
    setErrors({});
  }

  function applyDiscount(raw: string) {
    setPkgDiscount(raw);
    const pct = Number(toLatinDigits(raw));
    if (!(pct >= 0 && pct <= 100) || listPriceRials <= 0) return;
    setPkgFinal(String(Math.round((listPriceRials * (100 - pct) / 100) / 10)));
  }

  function applyFinal(raw: string) {
    setPkgFinal(raw);
    const finalRials = Number(toLatinDigits(raw) || 0) * 10;
    if (listPriceRials <= 0 || finalRials >= listPriceRials) { setPkgDiscount(""); return; }
    setPkgDiscount(String(Math.round(100 * (listPriceRials - finalRials) / listPriceRials)));
  }

  async function saveProduct(e: FormEvent) {
    e.preventDefault();
    if (!editingProduct) return;
    setBusy(true);
    try {
      await api(`/api/v1/admin/license-products/${editingProduct.id}`, {
        method: "PATCH",
        body: { nameFa: prodName.trim(), monthlyPriceRials: Number(prodPrice || 0) * 10, isActive: prodActive },
      });
      notify("محصول ذخیره شد");
      setEditingProduct(null);
      await load();
    } catch (err) {
      const f = err instanceof ApiError ? err.fields : {};
      setErrors(Object.keys(f).length ? Object.fromEntries(Object.entries(f).map(([k, v]) => [k, v[0]])) : { form: errorText(err) });
    } finally {
      setBusy(false);
    }
  }

  async function savePackage(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      const body = {
        name: pkgName.trim(), months: Number(pkgMonths), finalPriceRials: Number(pkgFinal || 0) * 10,
        showOnSite: pkgShowSite, isActiveForPurchase: pkgActive, productIds: pkgProductIds,
      };
      if (editingPackage === "new") await api("/api/v1/admin/license-packages", { body });
      else if (editingPackage) await api(`/api/v1/admin/license-packages/${editingPackage.id}`, { method: "PATCH", body });
      notify("پکیج ذخیره شد");
      setEditingPackage(null);
      await load();
    } catch (err) {
      const f = err instanceof ApiError ? err.fields : {};
      setErrors(Object.keys(f).length ? Object.fromEntries(Object.entries(f).map(([k, v]) => [k, v[0]])) : { form: errorText(err) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <AdminPage title="محصولات و پکیج‌ها" back="فهرست" onBack={onBack}>
      <p className="muted small">قیمت ماهانهٔ محصول و پکیج‌های قابل خرید. پلن‌های قدیمی فقط برای سابقه نگه‌داری می‌شوند.</p>

      <h3>محصولات</h3>
      {!products ? <Skeleton /> : (
        <div className="settings-list">
          {products.map((p) => (
            <button type="button" key={p.id} className={`settings-row${p.isActive ? "" : " inactive"}`} onClick={() => openProduct(p)}>
              <span className="settings-row-text">
                <span>{p.nameFa} <span className="muted small">· {FEATURE_LABELS[p.code] ?? p.code}</span>{!p.isActive && <span className="muted small"> · غیرفعال</span>}</span>
                <span className="muted small">ماهی {toman(p.monthlyPriceRials)}</span>
              </span>
              <strong className="font-num">{toman(p.monthlyPriceRials)}</strong>
            </button>
          ))}
        </div>
      )}

      <h3>پکیج‌ها</h3>
      {!packages ? <Skeleton /> : (
        <div className="settings-list">
          {packages.map((p) => (
            <button type="button" key={p.id} className={`settings-row${p.isActiveForPurchase ? "" : " inactive"}`} onClick={() => openPackage(p)}>
              <span className="settings-row-text">
                <span>{p.name}{!p.isActiveForPurchase && <span className="muted small"> · غیرفعال برای خرید</span>}</span>
                <span className="muted small">
                  {formatNumber(p.months)} ماه · {p.products.map((x) => x.nameFa).join(" + ")}
                  {p.discountPercent > 0 ? ` · ${formatNumber(p.discountPercent)}٪ تخفیف` : ""}
                  {p.showOnSite ? " · سایت" : ""}
                </span>
              </span>
              <strong className="font-num">{toman(p.finalPriceRials)}</strong>
            </button>
          ))}
        </div>
      )}
      <button type="button" onClick={() => openPackage("new")}>+ پکیج تازه</button>

      <h3>جدول مقایسه (سایت)</h3>
      <p className="muted small">فقط نمایشی است؛ دسترسی واقعی از لایسنس می‌آید.</p>
      {!comparison ? <Skeleton /> : (
        <div className="settings-list">
          {comparison.map((r) => (
            <button type="button" key={r.id} className={`settings-row${r.isActive ? "" : " inactive"}`}
              onClick={() => {
                setEditingCompare(r); setCmpTitle(r.title); setCmpFree(r.freeValue);
                setCmpCore(r.coreValue); setCmpFull(r.fullValue); setCmpActive(r.isActive); setErrors({});
              }}>
              <span className="settings-row-text">
                <span>{r.title}{!r.isActive && <span className="muted small"> · مخفی</span>}</span>
                <span className="muted small">{r.freeValue} · {r.coreValue} · {r.fullValue}</span>
              </span>
              <span className="muted" aria-hidden="true">‹</span>
            </button>
          ))}
        </div>
      )}
      <button type="button" onClick={() => {
        setEditingCompare("new"); setCmpTitle(""); setCmpFree("✓"); setCmpCore("✓"); setCmpFull("✓"); setCmpActive(true); setErrors({});
      }}>+ ردیف مقایسه</button>
      <button type="button" className="secondary" onClick={onLegacyPlans}>پلن‌های قدیمی</button>

      <BottomSheet open={!!editingProduct} title="ویرایش محصول" onClose={() => setEditingProduct(null)}>
        {editingProduct && (
          <form onSubmit={saveProduct} noValidate>
            <p className="muted small">کد امکان: <span className="font-num" dir="ltr">{editingProduct.code}</span> (ثابت است)</p>
            <Field label="نام" error={errors.nameFa}><input value={prodName} onChange={(e) => setProdName(e.target.value)} maxLength={80} /></Field>
            <Field label="قیمت ماهانه" error={errors.monthlyPriceRials ?? errors.form}>
              <NumberInput value={prodPrice} onChange={setProdPrice} max={11} suffix="تومان" />
            </Field>
            <label className="setting-row">
              <span><strong>فعال</strong><span className="muted small">خاموش: در پکیج تازه انتخاب نمی‌شود.</span></span>
              <input type="checkbox" role="switch" className="switch" checked={prodActive} onChange={(e) => setProdActive(e.target.checked)} />
            </label>
            <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
          </form>
        )}
      </BottomSheet>

      <BottomSheet open={!!editingPackage} title={editingPackage === "new" ? "پکیج تازه" : "ویرایش پکیج"} onClose={() => setEditingPackage(null)}>
        <form onSubmit={savePackage} noValidate>
          <Field label="نام" error={errors.name}><input value={pkgName} onChange={(e) => setPkgName(e.target.value)} maxLength={80} /></Field>
          <Field label="مدت" error={errors.months}>
            <div className="chips" role="group" aria-label="مدت">
              {PACKAGE_MONTHS.map((m) => (
                <button type="button" key={m} className={`chip-button${pkgMonths === String(m) ? " active" : ""}`}
                  onClick={() => setPkgMonths(String(m))}>{formatNumber(m)} ماه</button>
              ))}
            </div>
          </Field>
          <Field label="محصولات" error={errors.productIds}>
            <div className="chips" role="group" aria-label="محصولات">
              {activeProducts.map((p) => {
                const on = pkgProductIds.includes(p.id);
                return (
                  <button type="button" key={p.id} className={`chip-button${on ? " active" : ""}`} aria-pressed={on}
                    onClick={() => setPkgProductIds(on ? pkgProductIds.filter((x) => x !== p.id) : [...pkgProductIds, p.id])}>
                    {p.nameFa}
                  </button>
                );
              })}
            </div>
          </Field>
          <p className="muted small">قیمت اصلی: <strong className="font-num">{toman(listPriceRials)}</strong></p>
          <Field label="تخفیف (٪)" error={errors.discount}>
            <NumberInput value={pkgDiscount} onChange={applyDiscount} max={3} suffix="٪" />
          </Field>
          <Field label="قیمت نهایی" error={errors.finalPriceRials ?? errors.form}>
            <NumberInput value={pkgFinal} onChange={applyFinal} max={11} suffix="تومان" />
          </Field>
          <label className="setting-row">
            <span><strong>نمایش در سایت</strong><span className="muted small">صفحهٔ عمومی قیمت‌ها.</span></span>
            <input type="checkbox" role="switch" className="switch" checked={pkgShowSite} onChange={(e) => setPkgShowSite(e.target.checked)} />
          </label>
          <label className="setting-row">
            <span><strong>فعال برای خرید</strong><span className="muted small">خاموش: خرید جدید نمی‌پذیرد؛ سابقه می‌ماند.</span></span>
            <input type="checkbox" role="switch" className="switch" checked={pkgActive} onChange={(e) => setPkgActive(e.target.checked)} />
          </label>
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      </BottomSheet>

      <BottomSheet open={!!editingCompare} title={editingCompare === "new" ? "ردیف تازه" : "ویرایش ردیف"} onClose={() => setEditingCompare(null)}>
        <form onSubmit={async (e) => {
          e.preventDefault();
          setBusy(true);
          try {
            const body = { title: cmpTitle.trim(), freeValue: cmpFree.trim(), coreValue: cmpCore.trim(), fullValue: cmpFull.trim(), isActive: cmpActive };
            if (editingCompare === "new") await api("/api/v1/admin/license-comparison", { body });
            else if (editingCompare) await api(`/api/v1/admin/license-comparison/${editingCompare.id}`, { method: "PATCH", body });
            notify("ردیف ذخیره شد");
            setEditingCompare(null);
            await load();
          } catch (err) {
            const f = err instanceof ApiError ? err.fields : {};
            setErrors(Object.keys(f).length ? Object.fromEntries(Object.entries(f).map(([k, v]) => [k, v[0]])) : { form: errorText(err) });
          } finally {
            setBusy(false);
          }
        }} noValidate>
          <Field label="عنوان" error={errors.title}><input value={cmpTitle} onChange={(e) => setCmpTitle(e.target.value)} maxLength={80} /></Field>
          <Field label="رایگان" error={errors.freeValue}><input value={cmpFree} onChange={(e) => setCmpFree(e.target.value)} maxLength={40} /></Field>
          <Field label="پایه" error={errors.coreValue}><input value={cmpCore} onChange={(e) => setCmpCore(e.target.value)} maxLength={40} /></Field>
          <Field label="کامل" error={errors.fullValue ?? errors.form}><input value={cmpFull} onChange={(e) => setCmpFull(e.target.value)} maxLength={40} /></Field>
          <label className="setting-row">
            <span><strong>نمایش در جدول</strong></span>
            <input type="checkbox" role="switch" className="switch" checked={cmpActive} onChange={(e) => setCmpActive(e.target.checked)} />
          </label>
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      </BottomSheet>
    </AdminPage>
  );
}

function AdminPlans({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [plans, setPlans] = useState<Plan[] | null>(null);
  const [editing, setEditing] = useState<Plan | "new" | null>(null);
  const [name, setName] = useState("");
  const [months, setMonths] = useState("");
  const [price, setPrice] = useState("");
  const [active, setActive] = useState(true);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => api<Plan[]>("/api/v1/admin/plans").then(setPlans).catch(() => setPlans([])), []);
  useEffect(() => { load(); }, [load]);

  function open(p: Plan | "new") {
    setEditing(p);
    setName(p === "new" ? "" : p.name);
    setMonths(p === "new" ? "" : String(p.months));
    setPrice(p === "new" ? "" : String(Math.round(p.priceRials / 10)));
    setActive(p === "new" ? true : p.isActive);
    setErrors({});
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      const body = { name: name.trim(), months: Number(months), priceRials: Number(price || 0) * 10, isActive: active };
      if (editing === "new") await api("/api/v1/admin/plans", { body });
      else if (editing) await api(`/api/v1/admin/plans/${editing.id}`, { method: "PATCH", body });
      notify("ذخیره شد");
      setEditing(null);
      await load();
    } catch (err) {
      const f = err instanceof ApiError ? err.fields : {};
      setErrors(Object.keys(f).length ? Object.fromEntries(Object.entries(f).map(([k, v]) => [k, v[0]])) : { form: errorText(err) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <AdminPage title="پلن‌های قدیمی" back="محصولات" onBack={onBack}>
      <p className="muted small">فقط برای سابقه و موارد خاص. فروش جدید از «محصولات و پکیج‌ها» است.</p>
      {!plans ? <Skeleton /> : (
        <div className="settings-list">
          {plans.map((p) => (
            <button type="button" key={p.id} className={`settings-row${p.isActive ? "" : " inactive"}`} onClick={() => open(p)}>
              <span className="settings-row-text">
                <span>{p.name}{!p.isActive && <span className="muted small"> · غیرفعال</span>}</span>
                <span className="muted small">ماهی {toman(p.priceRials / p.months)}</span>
              </span>
              <strong className="font-num">{toman(p.priceRials)}</strong>
            </button>
          ))}
        </div>
      )}
      <button onClick={() => open("new")}>+ پلن تازه</button>
      <BottomSheet open={!!editing} title={editing === "new" ? "پلن تازه" : "ویرایش پلن"} onClose={() => setEditing(null)}>
        <form onSubmit={save} noValidate>
          <Field label="نام" error={errors.name}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} /></Field>
          <Field label="مدت (ماه)" error={errors.months}><NumberInput value={months} onChange={setMonths} max={2} suffix="ماه" /></Field>
          <Field label="قیمت" error={errors.priceRials ?? errors.form}><NumberInput value={price} onChange={setPrice} max={11} suffix="تومان" /></Field>
          <label className="setting-row">
            <span><strong>به مشتری‌ها نشان داده شود</strong><span className="muted small">خاموش: در فهرست قیمت نمی‌آید؛ سابقه‌اش می‌ماند.</span></span>
            <input type="checkbox" role="switch" className="switch" checked={active} onChange={(e) => setActive(e.target.checked)} />
          </label>
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      </BottomSheet>
    </AdminPage>
  );
}

type Question = { id: string; tenantId: string | null; text: string; sortOrder: number; isActive: boolean };

/**
 * The survey questions: general ones (no tenantId) or the extra ones of one business. Only the admin writes them;
 * a question is never deleted (answers keep its text) but switched off.
 */
function SurveyQuestions({ tenantId }: { tenantId?: string }) {
  const { notify } = useFeedback();
  const [rows, setRows] = useState<Question[] | null>(null);
  const [editing, setEditing] = useState<Question | "new" | null>(null);
  const [text, setText] = useState("");
  const [active, setActive] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const query = tenantId ? `?tenantId=${tenantId}` : "";
  const load = useCallback(() => api<Question[]>(`/api/v1/admin/survey-questions${query}`).then(setRows).catch(() => setRows([])), [query]);
  useEffect(() => { load(); }, [load]);

  function open(q: Question | "new") {
    setEditing(q);
    setText(q === "new" ? "" : q.text);
    setActive(q === "new" ? true : q.isActive);
    setError(null);
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      if (editing === "new") await api("/api/v1/admin/survey-questions", { body: { text: text.trim(), tenantId } });
      else if (editing) await api(`/api/v1/admin/survey-questions/${editing.id}`, { method: "PATCH", body: { text: text.trim(), isActive: active } });
      notify("ذخیره شد");
      setEditing(null);
      await load();
    } catch (err) {
      setError(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  if (!rows) return <Skeleton variant="lines" count={3} />;
  return (
    <>
      {rows.length === 0 && <p className="muted small">سؤالی ثبت نشده است.</p>}
      <div className="settings-list">
        {rows.map((q) => (
          <button type="button" key={q.id} className={`settings-row${q.isActive ? "" : " inactive"}`} onClick={() => open(q)}>
            <span className="settings-row-text">
              <span>{q.text}</span>
              {!q.isActive && <span className="muted small">غیرفعال؛ دیگر پرسیده نمی‌شود</span>}
            </span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
        ))}
      </div>
      <button onClick={() => open("new")}>+ سؤال تازه</button>
      <BottomSheet open={!!editing} title={editing === "new" ? "سؤال تازه" : "ویرایش سؤال"} onClose={() => setEditing(null)}>
        <form onSubmit={save} noValidate>
          <Field label="متن سؤال (۵ تا ۲۰۰ حرف)" error={error}>
            <input value={text} onChange={(e) => setText(e.target.value)} maxLength={200} placeholder="مثلاً از تمیزی وسیله هنگام تحویل چقدر راضی هستید؟" />
          </Field>
          {editing !== "new" && (
            <>
              <p className="hint">نظرهای قبلی با همان متنی که مشتری دیده بود می‌مانند.</p>
              <label className="setting-row">
                <span><strong>پرسیده شود</strong><span className="muted small">خاموش: از نظرسنجی‌های بعدی برداشته می‌شود.</span></span>
                <input type="checkbox" role="switch" className="switch" checked={active} onChange={(e) => setActive(e.target.checked)} />
              </label>
            </>
          )}
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      </BottomSheet>
    </>
  );
}

type StdRow = { id: string; kind: string; title: string; category: string; brand?: string | null; vehicleKinds: string[]; sortOrder: number; isActive: boolean };
type PkgRow = { id: string; title: string; description: string | null; vehicleKinds: string[]; sortOrder: number; isActive: boolean };
type PkgLine = { id: string; packageId: string; standardItemId: string; quantity: number; optional: boolean; sortOrder: number };

const GROUPS: { key: string; label: string; kinds: string[] }[] = [
  { key: "moto", label: "موتورسیکلت", kinds: ["motorcycle"] },
  { key: "car", label: "خودرو", kinds: ["car", "suv", "van", "pickup"] },
];
const groupOf = (kinds: string[]) => (kinds.includes("motorcycle") ? "moto" : "car");

/**
 * The shared starter list every business sees (no prices; each business keeps its own) and the ready-made packages.
 * Nothing is deleted: rows are switched off, because cases and price lists point at them.
 */
function AdminStandardCatalog({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [data, setData] = useState<{ items: StdRow[]; packages: PkgRow[]; lines: PkgLine[] } | null>(null);
  const [group, setGroup] = useState("moto");
  const [editing, setEditing] = useState<StdRow | "new" | null>(null);
  const [pkg, setPkg] = useState<PkgRow | "new" | null>(null);
  const [form, setForm] = useState({ kind: "part", title: "", category: "", brand: "", active: true });
  const [pkgForm, setPkgForm] = useState<{ title: string; description: string; active: boolean; lines: { id: string; qty: string; optional: boolean }[] }>(
    { title: "", description: "", active: true, lines: [] });
  const [picking, setPicking] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => api<{ items: StdRow[]; packages: PkgRow[]; lines: PkgLine[] }>("/api/v1/admin/standard-catalog").then(setData).catch(() => {}), []);
  useEffect(() => { load(); }, [load]);

  const kinds = GROUPS.find((g) => g.key === group)!.kinds;
  const items = (data?.items ?? []).filter((i) => groupOf(i.vehicleKinds) === group);
  const packages = (data?.packages ?? []).filter((p) => groupOf(p.vehicleKinds) === group);
  const categories = [...new Set(items.map((i) => i.category))];
  const byId = new Map((data?.items ?? []).map((i) => [i.id, i]));

  function openItem(row: StdRow | "new") {
    setEditing(row);
    setError(null);
    setForm(row === "new"
      ? { kind: "part", title: "", category: categories[0] ?? "", brand: "", active: true }
      : { kind: row.kind, title: row.title, category: row.category, brand: row.brand ?? "", active: row.isActive });
  }
  function openPkg(row: PkgRow | "new") {
    setPkg(row);
    setError(null);
    setPkgForm(row === "new" ? { title: "", description: "", active: true, lines: [] } : {
      title: row.title, description: row.description ?? "", active: row.isActive,
      lines: (data?.lines ?? []).filter((l) => l.packageId === row.id).map((l) => ({ id: l.standardItemId, qty: String(l.quantity), optional: l.optional })),
    });
  }

  async function save(work: () => Promise<unknown>, done: () => void) {
    setBusy(true);
    try {
      await work();
      notify("ذخیره شد");
      done();
      await load();
    } catch (err) {
      setError(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  function saveItem(e: FormEvent) {
    e.preventDefault();
    const body = { kind: form.kind, title: form.title.trim(), category: form.category.trim(), brand: form.brand.trim() || "", vehicleKinds: kinds, isActive: form.active };
    void save(() => editing === "new" ? api("/api/v1/admin/standard-catalog/items", { body })
      : api(`/api/v1/admin/standard-catalog/items/${(editing as StdRow).id}`, { method: "PATCH", body }), () => setEditing(null));
  }
  function savePkg(e: FormEvent) {
    e.preventDefault();
    const body = {
      title: pkgForm.title.trim(), description: pkgForm.description.trim(), vehicleKinds: kinds, isActive: pkgForm.active,
      lines: pkgForm.lines.map((l) => ({ standardItemId: l.id, quantity: Number(l.qty) || 1, optional: l.optional })),
    };
    void save(() => pkg === "new" ? api("/api/v1/admin/standard-catalog/packages", { body })
      : api(`/api/v1/admin/standard-catalog/packages/${(pkg as PkgRow).id}`, { method: "PATCH", body }), () => setPkg(null));
  }

  return (
    <AdminPage title="کالا و خدمات پرمصرف" back="فهرست" onBack={onBack}>
      <p className="muted small">فهرست مشترک همه‌ی کسب‌وکارها، بدون قیمت؛ هر کسب‌وکار قیمت خودش را یک بار می‌زند و برنامه به خاطر می‌سپارد.</p>
      <div className="segmented wide" role="radiogroup" aria-label="نوع وسیله">
        {GROUPS.map((g) => (
          <button type="button" key={g.key} role="radio" aria-checked={group === g.key} className={group === g.key ? "on" : ""} onClick={() => setGroup(g.key)}>{g.label}</button>
        ))}
      </div>
      {!data ? <Skeleton /> : (
        <>
          <h3>بسته‌های آماده</h3>
          <div className="settings-list">
            {packages.map((p) => (
              <button type="button" key={p.id} className={`settings-row${p.isActive ? "" : " inactive"}`} onClick={() => openPkg(p)}>
                <span className="settings-row-text">
                  <span>{p.title}{!p.isActive && <span className="muted small"> · غیرفعال</span>}</span>
                  <span className="muted small">
                    {(data.lines.filter((l) => l.packageId === p.id).map((l) => byId.get(l.standardItemId)?.title).filter(Boolean)).join("، ")}
                  </span>
                </span>
                <span className="muted" aria-hidden="true">‹</span>
              </button>
            ))}
          </div>
          <button onClick={() => openPkg("new")}>+ بسته‌ی تازه</button>

          {categories.map((cat) => (
            <section key={cat}>
              <h3>{cat}</h3>
              <div className="settings-list">
                {items.filter((i) => i.category === cat).map((i) => (
                  <button type="button" key={i.id} className={`settings-row${i.isActive ? "" : " inactive"}`} onClick={() => openItem(i)}>
                    <span className="settings-row-text">
                      <span>{i.brand ? `${i.title} · ${i.brand}` : i.title}{!i.isActive && <span className="muted small"> · غیرفعال</span>}</span>
                      <span className="muted small">{i.kind === "part" ? "کالا" : "اجرت و خدمات"}</span>
                    </span>
                    <span className="muted" aria-hidden="true">‹</span>
                  </button>
                ))}
              </div>
            </section>
          ))}
          <button onClick={() => openItem("new")}>+ قلم تازه</button>
        </>
      )}

      <BottomSheet open={!!editing} title={editing === "new" ? "قلم تازه" : "ویرایش قلم"} onClose={() => setEditing(null)}>
        <form onSubmit={saveItem} noValidate>
          <div className="segmented wide" role="radiogroup" aria-label="نوع">
            {[["part", "کالای مصرف‌شده"], ["labor", "اجرت و خدمات"]].map(([k, l]) => (
              <button type="button" key={k} role="radio" aria-checked={form.kind === k} className={form.kind === k ? "on" : ""} onClick={() => setForm({ ...form, kind: k })}>{l}</button>
            ))}
          </div>
          <Field label="عنوان"><input value={form.title} onChange={(e) => setForm({ ...form, title: e.target.value })} maxLength={120} /></Field>
          <Field label="برند (اختیاری)"><input value={form.brand} onChange={(e) => setForm({ ...form, brand: e.target.value })} maxLength={40} placeholder="مثلاً ایرانول" /></Field>
          <Field label="گروه">
            <input value={form.category} onChange={(e) => setForm({ ...form, category: e.target.value })} maxLength={40} list="std-categories" />
          </Field>
          <datalist id="std-categories">{categories.map((c) => <option key={c} value={c} />)}</datalist>
          {editing !== "new" && (
            <label className="setting-row">
              <span><strong>در فهرست نشان داده شود</strong><span className="muted small">خاموش: از پیشنهادها و بسته‌ها برداشته می‌شود.</span></span>
              <input type="checkbox" role="switch" className="switch" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} />
            </label>
          )}
          {error && <span className="error" role="alert">{error}</span>}
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      </BottomSheet>

      <BottomSheet open={!!pkg} title={pkg === "new" ? "بسته‌ی تازه" : "ویرایش بسته"} onClose={() => setPkg(null)}>
        <form onSubmit={savePkg} noValidate>
          <Field label="عنوان"><input value={pkgForm.title} onChange={(e) => setPkgForm({ ...pkgForm, title: e.target.value })} maxLength={80} /></Field>
          <Field label="توضیح کوتاه (اختیاری)"><input value={pkgForm.description} onChange={(e) => setPkgForm({ ...pkgForm, description: e.target.value })} maxLength={200} /></Field>
          <span className="label">ردیف‌ها</span>
          <ul className="package-lines">
            {pkgForm.lines.map((l, i) => (
              <li key={l.id}>
                <span>{byId.get(l.id)?.title}</span>
                <div className="package-fields">
                  <Field label="تعداد">
                    <input inputMode="decimal" dir="ltr" className="font-num" value={l.qty}
                      onChange={(e) => setPkgForm({ ...pkgForm, lines: pkgForm.lines.map((x, k) => (k === i ? { ...x, qty: toLatinDigits(e.target.value).replace(/[^\d.]/g, "").slice(0, 6) } : x)) })} />
                  </Field>
                  <label className="check">
                    <input type="checkbox" checked={l.optional} onChange={(e) => setPkgForm({ ...pkgForm, lines: pkgForm.lines.map((x, k) => (k === i ? { ...x, optional: e.target.checked } : x)) })} />
                    <span>اختیاری (پیش‌فرض تیک نخورده)</span>
                  </label>
                </div>
                <button type="button" className="link danger" onClick={() => setPkgForm({ ...pkgForm, lines: pkgForm.lines.filter((_, k) => k !== i) })}>برداشتن</button>
              </li>
            ))}
          </ul>
          <button type="button" onClick={() => setPicking(true)}>+ افزودن ردیف</button>
          {pkg !== "new" && (
            <label className="setting-row">
              <span><strong>به کسب‌وکارها نشان داده شود</strong><span className="muted small">خاموش: در «بسته‌ی آماده» نمی‌آید.</span></span>
              <input type="checkbox" role="switch" className="switch" checked={pkgForm.active} onChange={(e) => setPkgForm({ ...pkgForm, active: e.target.checked })} />
            </label>
          )}
          {error && <span className="error" role="alert">{error}</span>}
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      </BottomSheet>

      <SelectSheet open={picking} title="افزودن ردیف به بسته" value={null} onClose={() => setPicking(false)}
        items={items.filter((i) => i.isActive && !pkgForm.lines.some((l) => l.id === i.id)).map((i) => ({ value: i.id, label: i.title, group: i.category }))}
        onSelect={(v) => { if (v) setPkgForm({ ...pkgForm, lines: [...pkgForm.lines, { id: v, qty: "1", optional: false }] }); setPicking(false); }} />
    </AdminPage>
  );
}

type Brand = { id: string; name: string; isActive: boolean; branches: { id: string; name: string; isActive: boolean }[] };

/** Which brand a business belongs to (or none); the admin changes it here. */
function BrandPicker({ businessId, brandId, brandName, onChanged }: { businessId: string; brandId: string | null; brandName: string | null; onChanged: () => void }) {
  const { notify } = useFeedback();
  const [open, setOpen] = useState(false);
  const [brands, setBrands] = useState<Brand[]>([]);
  useEffect(() => { if (open) api<Brand[]>("/api/v1/admin/brands").then(setBrands).catch(() => {}); }, [open]);
  async function choose(v: string | null) {
    try {
      await api(`/api/v1/admin/businesses/${businessId}/brand`, { method: "PATCH", body: { brandId: v } });
      notify("ذخیره شد");
      setOpen(false);
      onChanged();
    } catch (err) {
      notify(errorText(err), "error");
    }
  }
  return (
    <>
      <SelectField label={brandName ?? undefined} placeholder="بدون برند (تک‌شعبه)" onOpen={() => setOpen(true)} />
      <SelectSheet open={open} title="برند این کسب‌وکار" value={brandId} noneLabel="بدون برند" onClose={() => setOpen(false)}
        items={brands.filter((x) => x.isActive).map((x) => ({ value: x.id, label: x.name, hint: `${formatNumber(x.branches.length)} شعبه` }))}
        onSelect={choose} />
    </>
  );
}

/**
 * Brands and branches. Only Arte creates branches: a new branch gets its owner (found or created by mobile), the free
 * trial, and optionally the settings, price list and staff of another branch. Cases, customers and money never copy.
 */
function AdminBrands({ onBack, onOpen }: { onBack: () => void; onOpen: (id: string) => void }) {
  const { notify } = useFeedback();
  const [brands, setBrands] = useState<Brand[] | null>(null);
  const [all, setAll] = useState<BusinessRow[]>([]);
  const [sheet, setSheet] = useState<null | "brand" | "branch">(null);
  const [brandName, setBrandName] = useState("");
  const [f, setF] = useState({ name: "", brandId: "", newBrand: "", type: "motorcycle_repair", mobile: "", owner: "", phone: "",
    copyFrom: "", copySettings: true, copyCatalog: true, copyStaff: false });
  const [picking, setPicking] = useState<null | "brand" | "copy">(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => {
    api<Brand[]>("/api/v1/admin/brands").then(setBrands).catch(() => setBrands([]));
    api<BusinessRow[]>("/api/v1/admin/businesses").then(setAll).catch(() => {});
  }, []);
  useEffect(() => { load(); }, [load]);

  function newBranch(brandId = "") {
    setErrors({});
    setF({ name: "", brandId, newBrand: "", type: "motorcycle_repair", mobile: "", owner: "", phone: "",
      copyFrom: brandId ? brands?.find((b) => b.id === brandId)?.branches[0]?.id ?? "" : "", copySettings: true, copyCatalog: true, copyStaff: false });
    setSheet("branch");
  }

  async function run(work: () => Promise<unknown>, done: string) {
    setBusy(true);
    try {
      await work();
      notify(done);
      setSheet(null);
      load();
    } catch (err) {
      const fields = err instanceof ApiError ? err.fields : {};
      setErrors(Object.keys(fields).length ? Object.fromEntries(Object.entries(fields).map(([k, v]) => [k, v[0]])) : { form: errorText(err) });
    } finally {
      setBusy(false);
    }
  }

  function saveBranch(e: FormEvent) {
    e.preventDefault();
    void run(() => api("/api/v1/admin/branches", { body: {
      name: f.name.trim(), brandId: f.brandId || undefined, newBrandName: !f.brandId && f.newBrand.trim() ? f.newBrand.trim() : undefined,
      businessType: f.type, ownerMobile: f.mobile, ownerName: f.owner.trim() || undefined, phone: f.phone.trim() || undefined,
      copyFromId: f.copyFrom || undefined, copySettings: f.copySettings, copyCatalog: f.copyCatalog, copyStaff: f.copyStaff,
    } }), "شعبه ساخته شد؛ ۱۵ پرونده رایگان");
  }

  const nameOf = (id: string) => all.find((b) => b.id === id)?.name;
  const inBrand = new Set(brands?.flatMap((b) => b.branches.map((x) => x.id)) ?? []);
  return (
    <AdminPage title="برندها و شعب" back="فهرست" onBack={onBack}>
      <p className="muted small">هر شعبه داده، همکاران و اشتراک جدا دارد؛ برند فقط شعب را کنار هم می‌گذارد. شعبه‌ی جدید ۱۵ پرونده رایگان دارد.</p>
      <div className="admin-tools">
        <button className="primary" onClick={() => newBranch()}>+ شعبه‌ی جدید</button>
        <button onClick={() => { setBrandName(""); setErrors({}); setSheet("brand"); }}>+ برند</button>
      </div>
      {!brands ? <Skeleton /> : brands.length === 0 ? (
        <p className="muted">هنوز برندی نیست. برای کسب‌وکاری که بیش از یک شعبه دارد، یک برند بسازید.</p>
      ) : brands.map((b) => (
        <section key={b.id}>
          <h3>{b.name}{!b.isActive && <span className="muted small"> · غیرفعال</span>}</h3>
          <div className="settings-list">
            {b.branches.map((x) => (
              <div key={x.id} className="admin-row-wrap">
                <button type="button" className={`settings-row${x.isActive ? "" : " inactive"}`} onClick={() => onOpen(x.id)}>
                  <span className="settings-row-text"><span>{x.name}</span>{!x.isActive && <span className="muted small">غیرفعال</span>}</span>
                  <span className="muted" aria-hidden="true">‹</span>
                </button>
                {x.isActive && <EnterButton id={x.id} mine={!!all.find((r) => r.id === x.id)?.mine} />}
              </div>
            ))}
          </div>
          <button className="link" onClick={() => newBranch(b.id)}>+ شعبه‌ی جدید در {b.name}</button>
        </section>
      ))}
      {all.length > 0 && <p className="muted small">{formatNumber(all.filter((x) => !inBrand.has(x.id)).length)} کسب‌وکار بدون برند (تک‌شعبه) هستند؛ از صفحه‌ی هر کسب‌وکار می‌شود برندش را تعیین کرد.</p>}

      <BottomSheet open={sheet === "brand"} title="برند جدید" onClose={() => setSheet(null)}>
        <form onSubmit={(e) => { e.preventDefault(); void run(() => api("/api/v1/admin/brands", { body: { name: brandName.trim() } }), "برند ساخته شد"); }} noValidate>
          <Field label="نام برند" error={errors.name ?? errors.form}><input value={brandName} onChange={(e) => setBrandName(e.target.value)} maxLength={120} /></Field>
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ساخت…" : "ساخت برند"}</button>
        </form>
      </BottomSheet>

      <BottomSheet open={sheet === "branch"} title="شعبه‌ی جدید" onClose={() => setSheet(null)}>
        <form onSubmit={saveBranch} noValidate>
          <Field label="نام شعبه" error={errors.name}><input value={f.name} onChange={(e) => setF({ ...f, name: e.target.value })} maxLength={120} placeholder="مثلاً آرمان روغن - شعبه‌ی ونک" /></Field>
          <div className="field">
            <span className="label">برند</span>
            <SelectField label={f.brandId ? brands?.find((b) => b.id === f.brandId)?.name : undefined} placeholder="بدون برند یا برند تازه" onOpen={() => setPicking("brand")} />
          </div>
          {!f.brandId && (
            <Field label="یا نام برند تازه (اختیاری)" error={errors.newBrandName}>
              <input value={f.newBrand} onChange={(e) => setF({ ...f, newBrand: e.target.value })} maxLength={120} />
            </Field>
          )}
          <div className="field">
            <span className="label">نوع کسب‌وکار</span>
            <div className="segmented wide wrap" role="radiogroup" aria-label="نوع کسب‌وکار">
              {BUSINESS_TYPE_OPTIONS.map((t) => (
                <button type="button" key={t.key} role="radio" aria-checked={f.type === t.key} className={f.type === t.key ? "on" : ""}
                  onClick={() => setF({ ...f, type: t.key })}>{t.label}</button>
              ))}
            </div>
          </div>
          <Field label="موبایل مدیر شعبه" error={errors.ownerMobile}><MobileInput value={f.mobile} onChange={(v) => setF({ ...f, mobile: v })} /></Field>
          <Field label="نام مدیر شعبه (اگر عضو جدید است)" error={errors.ownerName}><input value={f.owner} onChange={(e) => setF({ ...f, owner: e.target.value })} maxLength={80} /></Field>
          <Field label="تلفن شعبه (اختیاری)" error={errors.phone}><input value={f.phone} onChange={(e) => setF({ ...f, phone: e.target.value })} maxLength={20} inputMode="tel" dir="ltr" /></Field>
          <div className="field">
            <span className="label">کپی از شعبه‌ی دیگر (اختیاری)</span>
            <SelectField label={f.copyFrom ? nameOf(f.copyFrom) : undefined} placeholder="بدون کپی" onOpen={() => setPicking("copy")} />
          </div>
          {f.copyFrom && (
            <>
              <label className="check"><input type="checkbox" checked={f.copySettings} onChange={(e) => setF({ ...f, copySettings: e.target.checked })} /><span>تنظیمات (روند کار، پیامک، صفحه‌ی مشتری)</span></label>
              <label className="check"><input type="checkbox" checked={f.copyCatalog} onChange={(e) => setF({ ...f, copyCatalog: e.target.checked })} /><span>فهرست قیمت</span></label>
              <label className="check"><input type="checkbox" checked={f.copyStaff} onChange={(e) => setF({ ...f, copyStaff: e.target.checked })} /><span>همکاران (با همان نقش و دسترسی)</span></label>
              <p className="hint">پرونده‌ها، مشتری‌ها و پرداخت‌ها هیچ‌وقت کپی نمی‌شوند.</p>
            </>
          )}
          {errors.form && <span className="error" role="alert">{errors.form}</span>}
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ساخت شعبه…" : "ساخت شعبه (۱۵ پرونده رایگان)"}</button>
        </form>
      </BottomSheet>

      <SelectSheet open={picking === "brand"} title="برند" value={f.brandId || null} noneLabel="بدون برند" onClose={() => setPicking(null)}
        items={(brands ?? []).filter((b) => b.isActive).map((b) => ({ value: b.id, label: b.name }))}
        onSelect={(v) => { setF({ ...f, brandId: v ?? "" }); setPicking(null); }} />
      <SelectSheet open={picking === "copy"} title="کپی از شعبه" value={f.copyFrom || null} noneLabel="بدون کپی" onClose={() => setPicking(null)}
        items={all.map((b) => ({ value: b.id, label: b.name, hint: b.brand ?? undefined }))}
        onSelect={(v) => { setF({ ...f, copyFrom: v ?? "" }); setPicking(null); }} />
    </AdminPage>
  );
}

type LicenseOrderAdmin = {
  id: string; tenantId: string; shop: string | null; kind: string; packageName: string;
  finalPriceRials: number; status: string; createdAt: string; rejectReason: string | null;
};
const ORDER_STATUS: Record<string, string> = {
  pending: "در انتظار", approved: "تأیید شد", rejected: "رد شد", cancelled: "لغو شد",
};

function AdminLicenseOrders({ onBack, onOpen }: { onBack: () => void; onOpen: (id: string) => void }) {
  const { notify } = useFeedback();
  const [rows, setRows] = useState<LicenseOrderAdmin[] | null>(null);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState<string | null>(null);
  const load = useCallback(() => {
    api<LicenseOrderAdmin[]>("/api/v1/admin/license-orders?status=pending").then(setRows).catch(() => setRows([]));
  }, []);
  useEffect(() => { load(); }, [load]);

  async function act(id: string, path: "approve" | "reject" | "cancel") {
    if (path !== "approve" && reason.trim().length < 2) { notify("دلیل را بنویسید", "error"); return; }
    setBusy(id);
    try {
      await api(`/api/v1/admin/license-orders/${id}/${path}`, { method: "POST", body: path === "approve" ? {} : { reason: reason.trim() } });
      notify(path === "approve" ? "سفارش تأیید شد" : path === "reject" ? "سفارش رد شد" : "سفارش لغو شد");
      setReason("");
      load();
    } catch (e) { notify(e instanceof ApiError ? e.message : "انجام نشد", "error"); }
    finally { setBusy(null); }
  }

  async function openReceipt(id: string) {
    try {
      const blob = await apiBlob(`/api/v1/admin/license-orders/${id}/receipt`);
      window.open(URL.createObjectURL(blob), "_blank", "noopener");
    } catch (e) { notify(e instanceof ApiError ? e.message : "رسید باز نشد", "error"); }
  }

  return (
    <AdminPage title="سفارش‌های اشتراک" back="فهرست" onBack={onBack}>
      <Field label="دلیل رد یا لغو">
        <input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} />
      </Field>
      {!rows && <Skeleton />}
      {rows && rows.length === 0 && <p className="muted">سفارش در انتظاری نیست.</p>}
      <div className="settings-list">
        {rows?.map((o) => (
          <div key={o.id} className="card">
            <p><strong>{o.shop ?? "شعبه"}</strong> · {o.packageName}</p>
            <p className="muted small">{ORDER_STATUS[o.status] ?? o.status} · <span className="font-num">{formatNumber(Math.round(o.finalPriceRials / 10))}</span> تومان · {jalaliDate.format(new Date(o.createdAt))}</p>
            <div className="sheet-actions">
              <button type="button" className="secondary" onClick={() => openReceipt(o.id)}>رسید</button>
              <button type="button" className="secondary" onClick={() => onOpen(o.tenantId)}>شعبه</button>
              <button type="button" className="primary" disabled={busy === o.id} aria-busy={busy === o.id} onClick={() => act(o.id, "approve")}>{busy === o.id ? "در حال ثبت…" : "تأیید"}</button>
              <button type="button" disabled={busy === o.id} onClick={() => act(o.id, "reject")}>رد</button>
            </div>
          </div>
        ))}
      </div>
    </AdminPage>
  );
}

type BillingSettings = {
  supportPhone: string; bankCardNumber: string; bankCardHolderName: string;
  signupAlertEnabled: boolean; signupAlertMobiles: string[];
  signupDigestMinutes: number;
};

type PlatformSmsTextRow = {
  key: string; text: string; defaultText: string; isCustom: boolean; maxLength: number;
};

function AdminPlatformSettings({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [row, setRow] = useState<BillingSettings | null>(null);
  const [phone, setPhone] = useState("");
  const [card, setCard] = useState("");
  const [holder, setHolder] = useState("");
  const [alertOn, setAlertOn] = useState(false);
  const [mobiles, setMobiles] = useState("");
  const [digestMinutes, setDigestMinutes] = useState("30");
  const [welcome, setWelcome] = useState<PlatformSmsTextRow | null>(null);
  const [welcomeText, setWelcomeText] = useState("");
  const [busy, setBusy] = useState(false);
  const [welcomeBusy, setWelcomeBusy] = useState(false);

  useEffect(() => {
    api<BillingSettings>("/api/v1/admin/billing-settings").then((r) => {
      setRow(r);
      setPhone(r.supportPhone ?? "");
      setCard(r.bankCardNumber ?? "");
      setHolder(r.bankCardHolderName ?? "");
      setAlertOn(r.signupAlertEnabled);
      setMobiles((r.signupAlertMobiles ?? []).join("\n"));
      setDigestMinutes(String(r.signupDigestMinutes ?? 30));
    }).catch(() => setRow(null));
    api<PlatformSmsTextRow>("/api/v1/admin/sms/platform-texts/signup.welcome").then((r) => {
      setWelcome(r);
      setWelcomeText(r.text);
    }).catch(() => setWelcome(null));
  }, []);

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api("/api/v1/admin/billing-settings", {
        method: "PUT",
        body: {
          supportPhone: phone,
          bankCardNumber: card,
          bankCardHolderName: holder,
          signupAlertEnabled: alertOn,
          signupAlertMobiles: mobiles.split(/[\s,،]+/).map((s) => s.trim()).filter(Boolean),
          signupDigestMinutes: Number(toLatinDigits(digestMinutes).replace(/\D/g, "") || "30"),
        },
      });
      notify("تنظیمات ذخیره شد");
    } catch (err) { notify(err instanceof ApiError ? err.message : "ذخیره نشد", "error"); }
    finally { setBusy(false); }
  }

  async function saveWelcome(e: FormEvent) {
    e.preventDefault();
    setWelcomeBusy(true);
    try {
      await api("/api/v1/admin/sms/platform-texts/signup.welcome", {
        method: "PUT",
        body: { text: welcomeText },
      });
      const r = await api<PlatformSmsTextRow>("/api/v1/admin/sms/platform-texts/signup.welcome");
      setWelcome(r);
      setWelcomeText(r.text);
      notify("متن خوش‌آمد ذخیره شد");
    } catch (err) { notify(err instanceof ApiError ? err.message : "ذخیره نشد", "error"); }
    finally { setWelcomeBusy(false); }
  }

  async function resetWelcome() {
    setWelcomeBusy(true);
    try {
      await api("/api/v1/admin/sms/platform-texts/signup.welcome/reset", { method: "POST", body: {} });
      const r = await api<PlatformSmsTextRow>("/api/v1/admin/sms/platform-texts/signup.welcome");
      setWelcome(r);
      setWelcomeText(r.text);
      notify("متن پیش‌فرض برگردانده شد");
    } catch (err) { notify(err instanceof ApiError ? err.message : "برنگشت", "error"); }
    finally { setWelcomeBusy(false); }
  }

  return (
    <AdminPage title="تنظیمات پلتفرم" back="فهرست" onBack={onBack}>
      {!row ? <Skeleton /> : (
        <>
          <form className="plain-form" onSubmit={save}>
            <Field label="شماره پشتیبانی">
              <MobileInput value={phone} onChange={setPhone} />
            </Field>
            <Field label="شماره کارت">
              <input dir="ltr" inputMode="numeric" value={card} maxLength={16} onChange={(e) => setCard(toLatinDigits(e.target.value).replace(/\D/g, "").slice(0, 16))} />
            </Field>
            <Field label="نام صاحب کارت">
              <input value={holder} maxLength={80} onChange={(e) => setHolder(e.target.value)} />
            </Field>
            <label className="check">
              <input type="checkbox" checked={alertOn} onChange={(e) => setAlertOn(e.target.checked)} />
              <span>پیامک خلاصهٔ ثبت‌نام (از پنل مرکزی، ساعت ۸ تا ۲۳)</span>
            </label>
            <Field label="گیرنده‌های هشدار ثبت‌نام و بک‌آپ">
              <textarea value={mobiles} rows={3} onChange={(e) => setMobiles(e.target.value)} placeholder="هر شماره در یک خط" />
            </Field>
            <Field label="فاصلهٔ خلاصهٔ ثبت‌نام (دقیقه)">
              <input dir="ltr" inputMode="numeric" value={digestMinutes} maxLength={3}
                onChange={(e) => setDigestMinutes(toLatinDigits(e.target.value).replace(/\D/g, "").slice(0, 3))} />
            </Field>
            <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
          </form>

          {welcome && (
            <form className="plain-form" style={{ marginTop: "var(--sp-6)" }} onSubmit={saveWelcome}>
              <h3>متن پیامک خوش‌آمد ثبت‌نام</h3>
              <p className="muted small">
                به مالک شعبه بعد از ثبت‌نام فرستاده می‌شود. تگ مجاز: {"{{CustomerName}}"} و {"{{WorkshopName}}"}.
              </p>
              <Field label="متن">
                <textarea value={welcomeText} rows={5} maxLength={welcome.maxLength}
                  onChange={(e) => setWelcomeText(e.target.value)} />
              </Field>
              <div className="row-actions" style={{ display: "flex", gap: "var(--sp-2)", flexWrap: "wrap" }}>
                <button className="primary" disabled={welcomeBusy} aria-busy={welcomeBusy}>
                  {welcomeBusy ? "در حال ذخیره…" : "ذخیرهٔ متن"}
                </button>
                <button type="button" className="ghost" disabled={welcomeBusy || !welcome.isCustom} aria-busy={welcomeBusy}
                  onClick={() => void resetWelcome()}>
                  برگرداندن به پیش‌فرض
                </button>
              </div>
            </form>
          )}
        </>
      )}
    </AdminPage>
  );
}

type FunnelSlot = { count: number; visitors: number };
type SiteEventsSummary = {
  from: string; to: string;
  funnel: {
    pageView: FunnelSlot;
    pricingView?: FunnelSlot;
    festivalView?: FunnelSlot;
    ctaClick: FunnelSlot;
    signupOpen: FunnelSlot;
    otpRequested: FunnelSlot;
    signupCompleted: FunnelSlot;
  };
  bySource: { source: string; events: { name: string; count: number; visitors: number }[] }[];
};

function slotPair(v: FunnelSlot | undefined): FunnelSlot {
  return v ?? { count: 0, visitors: 0 };
}

const FUNNEL_STEPS: { key: keyof SiteEventsSummary["funnel"]; label: string }[] = [
  { key: "pageView", label: "بازدید صفحه" },
  { key: "pricingView", label: "دیدن قیمت" },
  { key: "festivalView", label: "دیدن جشنواره" },
  { key: "ctaClick", label: "کلیک شروع" },
  { key: "signupOpen", label: "باز شدن ثبت‌نام" },
  { key: "otpRequested", label: "درخواست کد" },
  { key: "signupCompleted", label: "ساخت کسب‌وکار" },
];

const EVENT_LABELS: Record<string, string> = {
  page_view: "بازدید", pricing_view: "قیمت", festival_view: "جشنواره", cta_click: "کلیک",
  signup_open: "ثبت‌نام", otp_requested: "کد", signup_completed: "تکمیل",
};

function AdminSiteEvents({ onBack }: { onBack: () => void }) {
  const [row, setRow] = useState<SiteEventsSummary | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<SiteEventsSummary>("/api/v1/admin/site-events/summary")
      .then((r) => { setRow(r); setError(null); })
      .catch((e) => setError(errorText(e)));
  }, []);

  return (
    <AdminPage title="قیف بازدید سایت" back="فهرست" onBack={onBack}>
      <p className="muted small">رویدادهای ناشناس سایت معرفی و مسیر ثبت‌نام — بدون IP و بدون شماره موبایل. بازهٔ پیش‌فرض ۳۰ روز اخیر.</p>
      {error && <p className="error" role="alert">{error}</p>}
      {!row && !error && <Skeleton />}
      {row && (
        <>
          <div className="admin-tiles">
            {FUNNEL_STEPS.map((s) => {
              const pair = slotPair(row.funnel[s.key]);
              return (
                <div key={s.key} className="admin-tile">
                  <span className="muted small">{s.label}</span>
                  <strong className="font-num">{formatNumber(pair.count)}</strong>
                  <span className="muted small font-num">{formatNumber(pair.visitors)} بازدیدکننده</span>
                </div>
              );
            })}
          </div>
          <p className="muted small">به تفکیک منبع (utm_source)</p>
          {row.bySource.length === 0 ? (
            <p className="muted">هنوز رویدادی ثبت نشده.</p>
          ) : (
            row.bySource.map((src) => (
              <div key={src.source} className="card admin-facts">
                <strong dir="ltr">{src.source === "(none)" ? "بدون منبع" : src.source}</strong>
                {src.events.map((e) => (
                  <p key={e.name} className="muted small">
                    {EVENT_LABELS[e.name] ?? e.name}
                    {" · "}
                    <span className="font-num">{formatNumber(e.count)}</span>
                    {" رویداد · "}
                    <span className="font-num">{formatNumber(e.visitors)}</span>
                    {" نفر"}
                  </p>
                ))}
              </div>
            ))
          )}
        </>
      )}
    </AdminPage>
  );
}

type FestivalAdmin = {
  enabled: boolean; capacity: number; used: number; remaining: number;
  freeMonths: number; discountPercent: number; discountMonths: number | null; discountUnlimited: boolean;
  excludedProductCodes: string[]; cardTitle: string | null; cardBody: string | null;
};

function AdminFestival({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [row, setRow] = useState<FestivalAdmin | null>(null);
  const [enabled, setEnabled] = useState(false);
  const [capacity, setCapacity] = useState("100");
  const [freeMonths, setFreeMonths] = useState("6");
  const [percent, setPercent] = useState("50");
  const [unlimited, setUnlimited] = useState(false);
  const [months, setMonths] = useState("12");
  const [excluded, setExcluded] = useState("");
  const [title, setTitle] = useState("");
  const [body, setBody] = useState("");
  const [mobile, setMobile] = useState("");
  const [busy, setBusy] = useState(false);
  const [releasing, setReleasing] = useState(false);
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);

  function apply(r: FestivalAdmin) {
    setRow(r);
    setEnabled(r.enabled);
    setCapacity(String(r.capacity));
    setFreeMonths(String(r.freeMonths));
    setPercent(String(r.discountPercent));
    setUnlimited(r.discountUnlimited);
    setMonths(r.discountMonths == null ? "" : String(r.discountMonths));
    setExcluded((r.excludedProductCodes ?? []).join("، "));
    setTitle(r.cardTitle ?? "");
    setBody(r.cardBody ?? "");
  }

  useEffect(() => {
    api<FestivalAdmin>("/api/v1/admin/festival").then(apply).catch(() => { setRow(null); setLoadFailed(true); });
  }, []);

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setFieldError(null);
    try {
      const saved = await api<FestivalAdmin>("/api/v1/admin/festival", {
        method: "PATCH",
        body: {
          enabled,
          capacity: Number(capacity || "0"),
          freeMonths: Number(freeMonths || "0"),
          discountPercent: Number(percent || "0"),
          discountUnlimited: unlimited,
          discountMonths: unlimited ? null : Number(months || "0"),
          excludedProductCodes: excluded.split(/[\s,،]+/).map((s) => s.trim()).filter(Boolean),
          cardTitle: title,
          cardBody: body,
        },
      });
      apply(saved);
      notify("تنظیمات جشنواره ذخیره شد");
    } catch (err) {
      if (err instanceof ApiError) {
        const first = Object.values(err.fields)[0]?.[0];
        setFieldError(first ?? err.message);
        notify(first ?? err.message, "error");
      } else notify("ذخیره نشد", "error");
    } finally { setBusy(false); }
  }

  async function release() {
    setReleasing(true);
    try {
      const res = await api<{ released: number }>("/api/v1/admin/festival/release", { method: "POST", body: { mobile } });
      notify(`سهم ${formatNumber(res.released)} شعبه آزاد شد؛ هدیه سر جایش ماند`);
      setMobile("");
      const fresh = await api<FestivalAdmin>("/api/v1/admin/festival");
      apply(fresh);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "آزاد نشد", "error");
    } finally { setReleasing(false); }
  }

  return (
    <AdminPage title="جشنواره" back="فهرست" onBack={onBack}>
      {loadFailed && !row ? <p className="error" role="alert">تنظیمات جشنواره بار نشد.</p> : !row ? <Skeleton /> : (
        <>
          <p className="muted small">تا وقتی خاموش است کسی هدیه نمی‌گیرد. شعبه‌های قبلی و شعبه‌ای که اینجا می‌سازید سهم ندارند. تغییر این صفحه روی برنده‌های قبلی اثر نمی‌گذارد.</p>
          <p className="card"><strong className="font-num">{formatNumber(row.remaining)}</strong> جای باقی‌مانده از {formatNumber(row.capacity)} · {formatNumber(row.used)} سهم گرفته‌اند</p>
          <form className="plain-form" onSubmit={save}>
            <label className="check">
              <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
              <span>جشنواره روشن است</span>
            </label>
            <Field label="ظرفیت (نفر)">
              <NumberInput value={capacity} onChange={setCapacity} max={6} />
            </Field>
            <Field label="ماه‌های رایگان">
              <NumberInput value={freeMonths} onChange={setFreeMonths} max={2} />
            </Field>
            <Field label="درصد تخفیف بعد از هدیه">
              <NumberInput value={percent} onChange={setPercent} max={3} />
            </Field>
            <label className="check">
              <input type="checkbox" checked={unlimited} onChange={(e) => setUnlimited(e.target.checked)} />
              <span>تخفیف بدون تاریخ پایان</span>
            </label>
            {!unlimited && (
              <Field label="مدت تخفیف (ماه، بعد از پایان هدیه)">
                <NumberInput value={months} onChange={setMonths} max={3} />
              </Field>
            )}
            <Field label="کد محصولات مستثنی از تخفیف">
              <input value={excluded} onChange={(e) => setExcluded(e.target.value)} placeholder="مثلاً media_survey" dir="ltr" />
            </Field>
            <Field label="عنوان کارت (خالی = متن ثابت سایت)">
              <input value={title} maxLength={120} onChange={(e) => setTitle(e.target.value)} />
            </Field>
            <Field label="متن کارت (خالی = متن ثابت سایت)">
              <textarea value={body} maxLength={400} rows={3} onChange={(e) => setBody(e.target.value)} />
            </Field>
            {fieldError && <p className="error" role="alert">{fieldError}</p>}
            <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
          </form>
          <h3>آزاد کردن سهم یک موبایل</h3>
          <p className="muted small">شعبه از ظرفیت خارج می‌شود. لایسنس هدیه پاک نمی‌شود.</p>
          <div className="plain-form">
            <Field label="موبایل مالک">
              <MobileInput value={mobile} onChange={setMobile} />
            </Field>
            <button type="button" className="block" disabled={releasing || mobile.length < 11} aria-busy={releasing} onClick={release}>
              {releasing ? "در حال آزاد کردن…" : "آزاد کردن سهم"}
            </button>
          </div>
        </>
      )}
    </AdminPage>
  );
}
