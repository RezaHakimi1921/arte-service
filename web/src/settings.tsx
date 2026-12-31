import { PersonDocs } from "./staffDocs";
import { useCallback, useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { api, apiBlob, ApiError } from "./api";
import { useFeedback } from "./feedback";
import { BottomSheet, SelectField, SelectSheet, SheetOption } from "./sheet";
import { Field, JalaliDateField, MobileInput, NumberInput, formatNumber, toLatinDigits } from "./ui";
import { resetWorkflow } from "./workflow";
import { SMS_PATTERNS, fillSms, type SmsKey } from "./smsTexts";

export type SettingsPage = "account" | "business" | "businessType" | "services" | "intake" | "workshop" | "checklistBindings" | "videotrash" | "finance" | "smsCredit" | "customer" | "catalog" | "receivables" | "staff" | "staffDocs" | "sources" | "appearance" | "reports" | "smsLogs" | "license" | "admin";

export { ROLE_NAMES } from "./labels";
import { ROLE_NAMES } from "./labels";
import { PushToggle } from "./push";
import { BusinessTypeCards, OfferedServicesPicker } from "./services";
import { BUSINESS_TYPE_OPTIONS, businessTypeLabel, CATALOG_SERVICES, profileSummary } from "./serviceCatalog";
import { Skeleton } from "./design";
import { SmsQueueSections } from "./smsQueue";
import { compress, COMPRESS_RECEIPT } from "./photos";

const APP_VERSION = "۰٫۵";

/* ───────── menu ───────── */

const ICON = {
  user: "M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
  shop: "M3 9l1.5-5h15L21 9M3 9h18M3 9v11h18V9M9 20v-6h6v6",
  rules: "M9 11l3 3L22 4M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11",
  price: "M20.6 13.4 13.4 20.6a2 2 0 0 1-2.8 0L3 13V3h10l7.6 7.6a2 2 0 0 1 0 2.8zM7.5 7.5h.01",
  credit: "M3 7h18v12H3zM3 11h18M7 15h4",
  staff: "M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM23 21v-2a4 4 0 0 0-3-3.9M16 3.1a4 4 0 0 1 0 7.8",
  theme: "M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z",
  report: "M3 3v18h18M7 15l4-4 3 3 5-6",
  vehicle: "M5 17h14M5 17a2 2 0 1 0 4 0M15 17a2 2 0 1 0 4 0M3 17v-5l2.5-5h13l2.5 5v5M3 12h18",
  services: "M14.7 6.3a4.5 4.5 0 0 0-5.6 5.6L3 18l3 3 6.1-6.1a4.5 4.5 0 0 0 5.6-5.6L15 12l-3-3 2.7-2.7Z",
  sms: "M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2zM8 9h8M8 13h5",
  license: "M9 12l2 2 4-4M12 3l7 3v6c0 4.5-3 7.7-7 9-4-1.3-7-4.5-7-9V6z",
  admin: "M3 3h7v7H3zM14 3h7v7h-7zM14 14h7v7h-7zM3 14h7v7H3z",
  help: "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20zM9.1 9a3 3 0 0 1 5.8 1c0 2-3 3-3 3M12 17h.01",
  logout: "M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9",
};

function Row({ icon, title, sub, onClick, danger }: { icon: keyof typeof ICON; title: string; sub?: string; onClick: () => void; danger?: boolean }) {
  return (
    <button className={`settings-row${danger ? " danger" : ""}`} onClick={onClick}>
      <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><path d={ICON[icon]} /></svg>
      <span className="settings-row-text">
        <span>{title}</span>
        {sub && <span className="muted small">{sub}</span>}
      </span>
      {!danger && <span className="chev" aria-hidden="true">‹</span>}
    </button>
  );
}

function Group({ title, children, tour }: { title: string; children: ReactNode; tour?: string }) {
  return (
    <section className="settings-group" data-tour={tour}>
      <h3>{title}</h3>
      <div className="settings-list">{children}</div>
    </section>
  );
}

/** One simple list; every item opens its own page with one job. */
export function SettingsHome({ name, mobile, role, can, onOpen, onSignOut, openMode, onTour, onRemoveSample, isPlatformAdmin, licenseText, serviceProfileSub, serviceProfileConfigured }: {
  name: string; mobile: string; role: string; can: (p: string) => boolean; onOpen: (p: SettingsPage) => void;
  onSignOut: () => void; openMode: boolean; onTour: () => void; onRemoveSample?: () => void;
  isPlatformAdmin: boolean; licenseText: string;
  serviceProfileSub?: string;
  serviceProfileConfigured?: boolean;
}) {
  const [smsCreditSub, setSmsCreditSub] = useState("موجودی و درخواست شارژ");
  useEffect(() => {
    let alive = true;
    api<{ parts: number }>("/api/v1/sms/wallet")
      .then((w) => { if (alive) setSmsCreditSub(`${formatNumber(w.parts)} پارت`); })
      .catch(() => {});
    return () => { alive = false; };
  }, []);

  async function logout() {
    await api("/api/v1/auth/logout", { method: "POST" }).catch(() => {});
    onSignOut();
  }
  return (
    <section className="settings">
      <h2>تنظیمات</h2>
      <Group title="حساب">
        <Row icon="user" title="حساب من" sub={`${name} · ${ROLE_NAMES[role] ?? role}`} onClick={() => onOpen("account")} />
      </Group>
      {can("settings.manage") && (
        <Group title="کسب‌وکار">
          <Row icon="shop" title="اطلاعات کسب‌وکار" sub="نام، تلفن، نشانی" onClick={() => onOpen("business")} />
          <Row icon="rules" title="راه‌های آشنایی مشتری" sub="گزینه‌های «چطور با ما آشنا شدید؟»" onClick={() => onOpen("sources")} />
          <Row icon="rules" title="نوع کسب‌وکار" sub="موتورسازی، خودرو، چندکاره…" onClick={() => onOpen("businessType")} />
          <Row icon="services" title="خدمات"
            sub={serviceProfileConfigured ? (serviceProfileSub ?? "تنظیم‌شده") : "مشخص نشده"}
            onClick={() => onOpen("services")} />
          <Row icon="license" title="اشتراک" sub={licenseText} onClick={() => onOpen("license")} />
          <Row icon="credit" title="مالی: کارتخوان و کارت‌ها" sub="انتخاب کارتخوان در پرداخت، کارت نمایشی برای مشتری" onClick={() => onOpen("finance")} />
          <Row icon="rules" title="فهرست‌ها و چک‌لیست" sub="ایراد، خدمات و چک‌لیست موتور و خودرو" onClick={() => onOpen("workshop")} />
          <Row icon="rules" title="چک‌لیست نوع درخواست" sub="سرویس و بازدید، عیب‌یابی و تعمیر" onClick={() => onOpen("checklistBindings")} />
          <Row icon="rules" title="فیلم‌های حذف‌شده" sub="تا ۳ روز قابل دیدن و بازگردانی" onClick={() => onOpen("videotrash")} />
          <Row icon="credit" title="شارژ پیامک" sub={smsCreditSub} onClick={() => onOpen("smsCredit")} />
          <Row icon="sms" title="پیامک و پیگیری مشتری" sub="لینک وضعیت پرونده و پیامک به مشتری" onClick={() => onOpen("customer")} />
          <Row icon="rules" title="قوانین پذیرش و روند کار" sub="مسئول الزامی، بررسی استاد، تأیید مشتری" onClick={() => onOpen("intake")} />
        </Group>
      )}
      {!can("settings.manage") && (role === "owner" || role === "supervisor") && (
        <Group title="پیامک">
          <Row icon="credit" title="صف و شارژ پیامک" sub={smsCreditSub} onClick={() => onOpen("smsCredit")} />
        </Group>
      )}
      {(can("cases.create") || can("payments.record") || can("reports.view")) && (
        <Group title="فروش">
          {can("reports.view") && <Row icon="report" title="گزارش‌ها" sub="فروش، دریافتی، نسیه‌ها، دستمزد کارکنان" onClick={() => onOpen("reports")} />}
          {can("reports.view") && <Row icon="sms" title="گزارش پیام‌های ارسالی" sub="پیامک‌های همین شعبه به مشتریان" onClick={() => onOpen("smsLogs")} />}
          {can("cases.create") && <Row icon="price" title="فهرست قیمت" sub="کالا، اجرت و خدمات" onClick={() => onOpen("catalog")} />}
        </Group>
      )}
      {(can("staff.manage") || role === "supervisor") && (
        <Group title="مدیریت" tour="staff">
          {can("staff.manage") && <Row icon="staff" title="کارکنان و دسترسی‌ها" onClick={() => onOpen("staff")} />}
          {role === "supervisor" && (
            <Row icon="staff" title="مدارک کارآموزها" onClick={() => onOpen("staffDocs")} />
          )}
        </Group>
      )}
      {isPlatformAdmin && (
        <Group title="آرته">
          <Row icon="admin" title="پنل مدیریت آرته" sub="کسب‌وکارها، اشتراک‌ها، قیمت‌ها" onClick={() => onOpen("admin")} />
        </Group>
      )}
      <Group title="سیستم">
        <Row icon="theme" title="ظاهر" sub="روشن یا تیره" onClick={() => onOpen("appearance")} />
        <Row icon="help" title="راهنمای برنامه" sub="تور معرفی روی پرونده‌ی نمونه" onClick={onTour} />
        {onRemoveSample && <Row icon="rules" title="حذف داده‌های نمونه" sub="مشتری و پرونده‌ای که برای آشنایی ساخته شد" onClick={onRemoveSample} />}
        {openMode
          ? <Row icon="user" title="ورود با حساب خودم" sub="خروج از نسخه‌ی نمایشی" onClick={logout} />
          : <Row icon="logout" title="خروج از حساب" onClick={logout} danger />}
      </Group>
      <p className="muted small version">آرته سرویس · نسخه {APP_VERSION} · <span dir="ltr" className="font-num">{mobile}</span></p>
    </section>
  );
}

export function SubPage({ title, onBack, children, backLabel = "تنظیمات" }: { title: string; onBack: () => void; children: ReactNode; backLabel?: string }) {
  return (
    <section>
      <button className="link back" onClick={onBack}>→ {backLabel}</button>
      <h2>{title}</h2>
      {children}
    </section>
  );
}

type ChecklistBindingRow = { requestTypeKey: string; requestTypeTitle: string; source: string; sourceTitle: string };
type ChecklistBindingsPayload = {
  bindings: ChecklistBindingRow[];
  sources: { key: string; title: string }[];
};

/** Map wrenching / diagnosis / repair to the motorcycle checklist or «none». */
export function ChecklistBindingsPage({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [data, setData] = useState<ChecklistBindingsPayload | null>(null);
  const [draft, setDraft] = useState<Record<string, string>>({});
  const [pick, setPick] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    api<ChecklistBindingsPayload>("/api/v1/request-type-checklist-bindings")
      .then((d) => {
        setData(d);
        setDraft(Object.fromEntries(d.bindings.map((b) => [b.requestTypeKey, b.source])));
      })
      .catch(() => setError("بارگذاری نشد"));
  }, []);
  useEffect(() => { load(); }, [load]);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!data) return;
    setBusy(true); setError(null);
    try {
      await api("/api/v1/request-type-checklist-bindings", {
        method: "PUT",
        body: { bindings: data.bindings.map((b) => ({ requestTypeKey: b.requestTypeKey, source: draft[b.requestTypeKey] })) },
      });
      notify("ذخیره شد");
      load();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ذخیره نشد");
    } finally {
      setBusy(false);
    }
  }

  const picking = data?.bindings.find((b) => b.requestTypeKey === pick) ?? null;
  const sourceTitle = (key: string) => data?.sources.find((s) => s.key === key)?.title ?? key;

  return (
    <SubPage title="چک‌لیست نوع درخواست" onBack={onBack}>
      {!data ? <Skeleton /> : (
        <form className="plain-form" onSubmit={save}>
          <p className="hint">برای سرویس و بازدید، عیب‌یابی و تعمیر مشخص کنید از چک‌لیست موتورسیکلت استفاده شود یا بدون چک‌لیست باشد. «سایر درخواست» چک‌لیست ندارد.</p>
          {data.bindings.map((b) => (
            <Field key={b.requestTypeKey} label={b.requestTypeTitle}>
              <SelectField
                label={sourceTitle(draft[b.requestTypeKey] ?? b.source)}
                placeholder="انتخاب کنید"
                onOpen={() => setPick(b.requestTypeKey)}
              />
            </Field>
          ))}
          {error && <span className="error" role="alert">{error}</span>}
          <button className="primary" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      )}
      <SelectSheet
        open={!!picking}
        title={picking?.requestTypeTitle ?? "منبع چک‌لیست"}
        value={picking ? (draft[picking.requestTypeKey] ?? null) : null}
        items={(data?.sources ?? []).map((s) => ({ value: s.key, label: s.title }))}
        onClose={() => setPick(null)}
        onSelect={(v) => {
          if (picking && v) setDraft((d) => ({ ...d, [picking.requestTypeKey]: v }));
          setPick(null);
        }}
      />
    </SubPage>
  );
}

/* ───────── account ───────── */

type Account = { displayName: string | null; username: string | null; mobile: string; hasPassword: boolean };

export function AccountPage({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [account, setAccount] = useState<Account | null>(null);
  const [displayName, setDisplayName] = useState("");
  const [username, setUsername] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [repeat, setRepeat] = useState("");
  const [currentPassword, setCurrentPassword] = useState("");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    api<Account>("/api/v1/account").then((a) => {
      setAccount(a);
      setDisplayName(a.displayName ?? "");
      setUsername(a.username ?? "");
    }).catch(() => {});
  }, []);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    if (newPassword && newPassword !== repeat) {
      setErrors({ repeat: "تکرار رمز یکسان نیست." });
      return;
    }
    setErrors({});
    setBusy(true);
    try {
      const body: Record<string, string> = { displayName };
      if (username && username !== account?.username) body.username = username;
      if (newPassword) body.newPassword = newPassword;
      if (account?.hasPassword && (body.username || body.newPassword)) body.currentPassword = currentPassword;
      setAccount(await api<Account>("/api/v1/account", { method: "PUT", body }));
      setNewPassword("");
      setRepeat("");
      setCurrentPassword("");
      notify("ذخیره شد");
    } catch (err) {
      if (err instanceof ApiError) {
        const fields = Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k, v[0]]));
        setErrors(Object.keys(fields).length ? fields : { form: err.message });
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <SubPage title="حساب من" onBack={onBack}>
      {!account ? <Skeleton /> : (
        <>
        <div className="settings-list"><PushToggle /></div>
        <form className="plain-form" onSubmit={save} noValidate>
          <Field label="نام نمایشی" error={errors.displayName}>
            <input value={displayName} onChange={(e) => setDisplayName(e.target.value)} maxLength={80} />
          </Field>
          {/* The mobile number is the sign-in name; the password is optional (sign-in by SMS code always works). */}
          <Field label="شماره تماس و ورود (قابل ویرایش نیست)">
            <input dir="ltr" className="font-num" value={account.mobile} readOnly autoComplete="username" />
          </Field>
          <p className="hint">برای ورود با رمز، همین شماره را بزنید و رمزی که این‌جا می‌گذارید. ورود با کد پیامکی همیشه هم فعال است.</p>
          <Field label={account.hasPassword ? "رمز جدید (خالی بگذارید تا عوض نشود)" : "رمز عبور (حداقل ۱۰ کاراکتر)"} error={errors.newPassword}>
            <input type="password" dir="ltr" autoComplete="new-password" value={newPassword} onChange={(e) => setNewPassword(e.target.value)} />
          </Field>
          <Field label="تکرار رمز" error={errors.repeat}>
            <input type="password" dir="ltr" autoComplete="new-password" value={repeat} onChange={(e) => setRepeat(e.target.value)} />
          </Field>
          {account.hasPassword && (
            <Field label="رمز فعلی" error={errors.currentPassword}>
              <input type="password" dir="ltr" autoComplete="current-password" value={currentPassword} onChange={(e) => setCurrentPassword(e.target.value)} />
            </Field>
          )}
          {errors.form && <span className="error" role="alert">{errors.form}</span>}
          <button className="primary" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
        </>
      )}
    </SubPage>
  );
}

/* ───────── business ───────── */

type ServiceProfileDto = { configured: boolean; summary: string | null; serviceKeys: string[] };

type PendingTypeRequest = { id: string; fromType: string; toType: string; note: string | null; createdAt: string };

type BusinessSettings = {
  name: string; phone: string | null; address: string | null;
  requireAssigneeOnIntake: boolean; primaryIntake?: string; requireCustomerApproval: boolean; requireFinalReview: boolean;
  businessType: string; otherActivityText: string | null; vehicleKinds: string[];
  offeredServiceKeys: string[] | null;
  serviceProfile: ServiceProfileDto;
  pendingTypeRequest: PendingTypeRequest | null;
  allowedDomainKeys?: string[];
  customerSmsEnabled: boolean; smsOnOpened: boolean; smsOnReady: boolean; smsOnDelivered: boolean;
  trackShowStages: boolean; trackShowItems: boolean; trackShowAmounts: boolean; photosVisibleByDefault: boolean;
  surveyEnabled: boolean; surveySendOn: boolean; surveyDelayMinutes: number; surveyAlertBelow: number; requireTransferReceipt: boolean;
  requirePaymentBeforeWork: boolean; carChecklistEnabled?: boolean; trackShowPhone: boolean; instagramId: string | null; hasLogo?: boolean;
  mapNeshanUrl: string | null; mapGoogleUrl: string | null; mapWazeUrl: string | null; mapBaladUrl: string | null; websiteUrl: string | null;
  smsOnWaitingPart: boolean; smsToMasterOnFinished: boolean;
};

function delayText(m: number) {
  const n = (x: number) => new Intl.NumberFormat("fa-IR").format(x);
  if (m < 60) return `${n(m)} دقیقه`;
  const h = Math.floor(m / 60), r = m % 60;
  return r ? `${n(h)} ساعت و ${n(r)} دقیقه` : `${n(h)} ساعت`;
}

const SURVEY_DELAYS: [number, string][] = [[30, "۳۰ دقیقه"], [60, "۱ ساعت"], [180, "۳ ساعت"], [1440, "۲۴ ساعت"]];

/** @deprecated use BUSINESS_TYPE_OPTIONS from serviceCatalog */
export const BUSINESS_TYPES = BUSINESS_TYPE_OPTIONS;

/**
 * Business settings with instant switches: a change shows at once and only that change is sent; changes go to the
 * server one after another, so quick taps are never lost or overwritten by an older copy. On an error the page
 * reloads the saved values.
 */
function useBusinessSettings(onSaved: () => void) {
  const { notify } = useFeedback();
  const [s, setS] = useState<BusinessSettings | null>(null);
  const [busy, setBusy] = useState(false);
  const queue = useRef<Promise<void>>(Promise.resolve());
  const load = useCallback(() => api<BusinessSettings>("/api/v1/settings/business").then(setS).catch(() => {}), []);
  useEffect(() => { load(); }, [load]);

  const save = useCallback((next: Partial<BusinessSettings>) => {
    setS((prev) => (prev ? { ...prev, ...next } : prev));
    queue.current = queue.current.then(async () => {
      setBusy(true);
      try {
        await api<BusinessSettings>("/api/v1/settings/business", { method: "PUT", body: next });
        resetWorkflow();
        notify("ذخیره شد");
        onSaved();
      } catch (err) {
        notify(err instanceof ApiError ? err.message : "ذخیره نشد", "error");
        await load();
      } finally {
        setBusy(false);
      }
    });
  }, [notify, onSaved, load]);
  return { s, setS, save, busy, reload: load };
}

/** The shop logo: shown on the customer page in place of the generic wrench icon. Resized on the phone to 512px (PNG keeps transparency). */
function LogoField({ has, onChange }: { has: boolean; onChange: (v: boolean) => void }) {
  const { notify } = useFeedback();
  const [url, setUrl] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    let alive = true, made: string | null = null;
    setUrl(null);
    if (has) apiBlob("/api/v1/settings/business/logo").then((b) => { if (alive) { made = URL.createObjectURL(b); setUrl(made); } }).catch(() => {});
    return () => { alive = false; if (made) URL.revokeObjectURL(made); };
  }, [has]);

  async function pick(file: File | undefined) {
    if (!file) return;
    setBusy(true);
    try {
      const bmp = await createImageBitmap(file);
      const scale = Math.min(1, 512 / Math.max(bmp.width, bmp.height));
      const canvas = document.createElement("canvas");
      canvas.width = Math.round(bmp.width * scale); canvas.height = Math.round(bmp.height * scale);
      canvas.getContext("2d")!.drawImage(bmp, 0, 0, canvas.width, canvas.height);
      const blob = await new Promise<Blob>((res, rej) => canvas.toBlob((b) => (b ? res(b) : rej(new Error("x"))), "image/png"));
      const form = new FormData();
      form.append("file", blob, "logo.png");
      await api("/api/v1/settings/business/logo", { body: form });
      onChange(true); notify("لوگو ذخیره شد");
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "لوگو بارگذاری نشد؛ عکس دیگری امتحان کنید.", "error");
    } finally { setBusy(false); }
  }

  async function remove() {
    setBusy(true);
    try { await api("/api/v1/settings/business/logo", { method: "DELETE" }); onChange(false); notify("لوگو برداشته شد"); }
    catch { notify("برداشتن لوگو انجام نشد", "error"); }
    finally { setBusy(false); }
  }

  return (
    <div className="field">
      <span className="label">لوگو</span>
      <div className="logo-row">
        <span className="logo-preview">{url ? <img src={url} alt="لوگوی کسب‌وکار" /> : <span className="muted small">بدون لوگو</span>}</span>
        <label className={`button secondary${busy ? " busy" : ""}`} aria-busy={busy}>
          <input type="file" accept="image/png,image/jpeg,image/webp" hidden disabled={busy} onChange={(e) => { void pick(e.target.files?.[0]); e.target.value = ""; }} />
          {busy ? "در حال ذخیره…" : has ? "تغییر لوگو" : "انتخاب لوگو"}
        </label>
        {has && <button type="button" className="link danger" disabled={busy} onClick={remove}>برداشتن</button>}
      </div>
      <p className="hint">در لینک مشتری به‌جای آیکن آچار نشان داده می‌شود.</p>
    </div>
  );
}

export function ServicesProfilePage({ onBack, onSaved }: { onBack: () => void; onSaved: () => void }) {
  const { s, save, busy } = useBusinessSettings(onSaved);
  const [keys, setKeys] = useState<string[]>([]);
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [strippedNote, setStrippedNote] = useState(false);
  const configured = s?.serviceProfile?.configured ?? false;
  const summary = s?.serviceProfile?.summary ?? (keys.length > 0 ? profileSummary(keys) : null);

  useEffect(() => {
    if (!s) return;
    const raw = s.offeredServiceKeys ?? s.serviceProfile?.serviceKeys ?? [];
    const experimental = raw.filter((k) => CATALOG_SERVICES.find((x) => x.key === k)?.experimental);
    if (experimental.length > 0) setStrippedNote(true);
    setKeys(raw.filter((k) => !CATALOG_SERVICES.find((x) => x.key === k)?.experimental));
  }, [s]);

  function submit(e: FormEvent) {
    e.preventDefault();
    if (keys.length === 0) {
      setFieldError("دست‌کم یک خدمت را انتخاب کنید.");
      return;
    }
    setFieldError(null);
    save({ offeredServiceKeys: keys });
  }

  return (
    <SubPage title="خدمات" onBack={onBack}>
      {!s ? <Skeleton /> : (
        <>
          <p className="muted small">نوع فعلی: {businessTypeLabel(s.businessType)}
            {s.businessType === "other" && s.otherActivityText ? ` — ${s.otherActivityText}` : ""}
          </p>
          {!configured && <p className="settings-cta muted">خدماتی که ارائه می‌دهید را مشخص کنید.</p>}
          {configured && summary && <p className="profile-summary" role="status">{summary}</p>}
          {strippedNote && (
            <p className="hint" role="status">حوزه‌های آزمایشی از فهرست برداشته شدند؛ با ذخیره دیگر در پروفایل نمی‌مانند.</p>
          )}
          <form className="plain-form" onSubmit={(e) => { void submit(e); }} noValidate>
            <OfferedServicesPicker
              businessType={s.businessType}
              value={keys}
              onChange={(next) => { setKeys(next); if (next.length > 0) setFieldError(null); }}
              invalid={!!fieldError}
            />
            {fieldError && <span className="error" role="alert">{fieldError}</span>}
            <button className="primary" disabled={busy} aria-busy={busy}>
              {busy ? "در حال ذخیره…" : "ذخیرهٔ خدمات"}
            </button>
          </form>
          <p className="hint">فهرست «خدمات درخواستی» در پذیرش از روی همین انتخاب‌ها فیلتر می‌شود. برای تغییر نوع از «نوع کسب‌وکار» درخواست بدهید.</p>
        </>
      )}
    </SubPage>
  );
}

export function BusinessTypePage({ onBack, onSaved }: { onBack: () => void; onSaved: () => void }) {
  const { notify } = useFeedback();
  const { s, busy: settingsBusy, reload } = useBusinessSettings(onSaved);
  const [sheet, setSheet] = useState(false);
  const [toType, setToType] = useState("");
  const [note, setNote] = useState("");
  const [otherText, setOtherText] = useState("");
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const pending = s?.pendingTypeRequest ?? null;

  async function cancelPending() {
    setBusy(true);
    try {
      await api("/api/v1/settings/business/type-request", { method: "DELETE" });
      notify("درخواست لغو شد");
      await reload();
      onSaved();
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "لغو نشد", "error");
    } finally {
      setBusy(false);
    }
  }

  async function submitRequest(e: FormEvent) {
    e.preventDefault();
    if (!toType) { setFieldError("نوع تازه را انتخاب کنید."); return; }
    if (toType === s?.businessType && toType !== "other") {
      setFieldError("همین نوع الان فعال است.");
      return;
    }
    if (toType === "other" && otherText.trim().length < 2) {
      setFieldError("چه کاری انجام می‌دهید را بنویسید.");
      return;
    }
    setFieldError(null);
    setBusy(true);
    try {
      await api("/api/v1/settings/business/type-request", {
        method: "POST",
        body: {
          toType,
          note: note.trim() || undefined,
          otherActivityText: toType === "other" ? otherText.trim() : undefined,
        },
      });
      notify("درخواست ثبت شد");
      setSheet(false);
      setNote("");
      setOtherText("");
      setToType("");
      await reload();
      onSaved();
    } catch (err) {
      const fields = err instanceof ApiError ? err.fields : {};
      const first = Object.values(fields)[0]?.[0];
      setFieldError(first ?? (err instanceof ApiError ? err.message : "ثبت نشد"));
    } finally {
      setBusy(false);
    }
  }

  return (
    <SubPage title="نوع کسب‌وکار" onBack={onBack}>
      {!s ? <Skeleton /> : (
        <>
          <div className="card admin-facts">
            <p><span className="muted">نوع فعلی:</span> <strong>{businessTypeLabel(s.businessType)}</strong></p>
            {s.businessType === "other" && s.otherActivityText && (
              <p className="muted small">{s.otherActivityText}</p>
            )}
          </div>
          {pending ? (
            <div className="card" role="status">
              <p><strong>در انتظار تأیید آرته</strong></p>
              <p className="muted small">
                درخواست تغییر به «{businessTypeLabel(pending.toType)}»
                {pending.note ? ` — ${pending.note}` : ""}
              </p>
              <button type="button" className="secondary" disabled={busy || settingsBusy} aria-busy={busy}
                onClick={() => { void cancelPending(); }}>
                {busy ? "در حال لغو…" : "لغو درخواست"}
              </button>
            </div>
          ) : (
            <button type="button" className="primary" onClick={() => { setSheet(true); setFieldError(null); }}>
              درخواست تغییر نوع
            </button>
          )}
          <p className="hint">تغییر نوع با تأیید آرته انجام می‌شود. خدمات خارج از نوع تازه از فهرست برداشته می‌شوند؛ پرونده‌های قبلی دست نمی‌خورند.</p>

          <BottomSheet open={sheet} title="درخواست تغییر نوع" onClose={() => setSheet(false)}>
            <form onSubmit={(e) => { void submitRequest(e); }} noValidate>
              <span className="label">نوع تازه</span>
              <BusinessTypeCards value={toType} onChange={(k) => { setToType(k); setFieldError(null); }} />
              {toType === "other" && (
                <Field label="چه کاری انجام می‌دهید؟">
                  <input value={otherText} onChange={(e) => setOtherText(e.target.value)} maxLength={80} />
                </Field>
              )}
              <Field label="توضیح کوتاه (اختیاری)">
                <input value={note} onChange={(e) => setNote(e.target.value)} maxLength={200} placeholder="چرا می‌خواهید نوع را عوض کنید؟" />
              </Field>
              {fieldError && <span className="error" role="alert">{fieldError}</span>}
              <div className="sheet-actions">
                <button type="submit" className="primary" disabled={busy} aria-busy={busy}>
                  {busy ? "در حال ثبت…" : "ثبت درخواست"}
                </button>
              </div>
            </form>
          </BottomSheet>
        </>
      )}
    </SubPage>
  );
}

export function BusinessPage({ onBack, onSaved }: { onBack: () => void; onSaved: () => void }) {
  const { s, setS, save, busy } = useBusinessSettings(onSaved);
  return (
    <SubPage title="اطلاعات کسب‌وکار" onBack={onBack}>
      {!s ? <Skeleton /> : (
        <form className="plain-form" onSubmit={(e) => { e.preventDefault(); save({ name: s.name, phone: s.phone ?? "", address: s.address ?? "", websiteUrl: s.websiteUrl ?? "", instagramId: s.instagramId ?? "", mapNeshanUrl: s.mapNeshanUrl ?? "", mapGoogleUrl: s.mapGoogleUrl ?? "", mapWazeUrl: s.mapWazeUrl ?? "", mapBaladUrl: s.mapBaladUrl ?? "" }); }}>
          <Field label="نام کسب‌وکار"><input value={s.name} onChange={(e) => setS({ ...s, name: e.target.value })} maxLength={120} /></Field>
          <LogoField has={!!s.hasLogo} onChange={(v) => setS({ ...s, hasLogo: v })} />
          <Field label="تلفن"><input type="tel" inputMode="tel" dir="ltr" value={s.phone ?? ""} onChange={(e) => setS({ ...s, phone: e.target.value })} maxLength={20} /></Field>
          <Field label="نشانی"><textarea rows={2} value={s.address ?? ""} onChange={(e) => setS({ ...s, address: e.target.value })} maxLength={300} /></Field>
          <Switch title="نمایش شماره‌ی تلفن در لینک مشتری" sub="با دکمه‌ی تماس پایین صفحه‌ی پیگیری نشان داده می‌شود." checked={s.trackShowPhone} disabled={busy}
            onChange={(v) => save({ trackShowPhone: v })} />
          <h3>وب، اینستاگرام و نقشه</h3>
          <p className="hint">فقط مواردی که پر کنید در لینک مشتری نشان داده می‌شود. لینک نقشه باید https باشد؛ آدرس سایت را با یا بدون https بزنید.</p>
          <Field label="آدرس سایت"><input dir="ltr" inputMode="url" value={s.websiteUrl ?? ""} onChange={(e) => setS({ ...s, websiteUrl: e.target.value })} maxLength={300} placeholder="artepersia.com" /></Field>
          <Field label="آیدی اینستاگرام"><input dir="ltr" value={s.instagramId ?? ""} onChange={(e) => setS({ ...s, instagramId: e.target.value })} maxLength={30} placeholder="my_shop" /></Field>
          <Field label="لینک نشان"><input dir="ltr" inputMode="url" value={s.mapNeshanUrl ?? ""} onChange={(e) => setS({ ...s, mapNeshanUrl: e.target.value })} maxLength={300} /></Field>
          <Field label="لینک گوگل‌مپ"><input dir="ltr" inputMode="url" value={s.mapGoogleUrl ?? ""} onChange={(e) => setS({ ...s, mapGoogleUrl: e.target.value })} maxLength={300} /></Field>
          <Field label="لینک ویز"><input dir="ltr" inputMode="url" value={s.mapWazeUrl ?? ""} onChange={(e) => setS({ ...s, mapWazeUrl: e.target.value })} maxLength={300} /></Field>
          <Field label="لینک بلد"><input dir="ltr" inputMode="url" value={s.mapBaladUrl ?? ""} onChange={(e) => setS({ ...s, mapBaladUrl: e.target.value })} maxLength={300} /></Field>
          <button className="primary" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        </form>
      )}
    </SubPage>
  );
}

function Switch({ title, sub, checked, disabled, onChange, link }: {
  title: string; sub: string; checked: boolean; disabled: boolean; onChange: (v: boolean) => void;
  /** A small action inside the row (e.g. see the SMS text); tapping it never flips the switch. */
  link?: { label: string; onClick: () => void };
}) {
  return (
    <label className="setting-row">
      <span>
        <strong>{title}</strong><span className="muted small">{sub}</span>
        {link && <button type="button" className="link row-link" onClick={(e) => { e.preventDefault(); link.onClick(); }}>{link.label}</button>}
      </span>
      <input type="checkbox" role="switch" className="switch" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
    </label>
  );
}

const INTAKE_PRIMARY = [
  { value: "auto", label: "خودکار", hint: "بر اساس خدمات مجموعه" },
  { value: "quick", label: "ثبت سریع", hint: "دکمهٔ اصلی، ثبت سریع است" },
  { value: "full", label: "پذیرش کامل", hint: "دکمهٔ اصلی، پذیرش کامل است" },
];

export function IntakeRulesPage({ onBack, onSaved }: { onBack: () => void; onSaved: () => void }) {
  const { s, save } = useBusinessSettings(onSaved);
  const [pickIntake, setPickIntake] = useState(false);
  const primary = s?.primaryIntake && INTAKE_PRIMARY.some((o) => o.value === s.primaryIntake) ? s.primaryIntake : "auto";
  return (
    <SubPage title="قوانین پذیرش و روند کار" onBack={onBack}>
      {!s ? <Skeleton /> : (
        <div className="settings-list">
          <div className="setting-row block">
            <span>
              <strong>دکمهٔ اصلی پذیرش</strong>
              <span className="muted small">خودکار: اگر فقط روغن، لاستیک یا باتری دارید ثبت سریع جلو است.</span>
            </span>
            <SelectField label={INTAKE_PRIMARY.find((o) => o.value === primary)?.label} placeholder="خودکار" onOpen={() => setPickIntake(true)} />
          </div>
          <Switch title="تعیین مسئول هنگام پذیرش الزامی باشد" sub="هر پرونده جدید همان لحظه به یک همکار سپرده شود."
            checked={s.requireAssigneeOnIntake} disabled={false} onChange={(v) => save({ requireAssigneeOnIntake: v })} />
          <Switch title="بررسی نهایی توسط استاد" sub="شاگرد پایان کار را اعلام می‌کند، استاد بررسی و تأیید می‌کند، بعد به مشتری اطلاع داده می‌شود."
            checked={s.requireFinalReview} disabled={false} onChange={(v) => save({ requireFinalReview: v })} />
          <Switch title="تأیید هزینه توسط مشتری قبل از تعمیر" sub="بعد از عیب‌یابی، کار تا تأیید مشتری متوقف می‌ماند. معمولاً لازم نیست چون مشتری خودش کار را سپرده است."
            checked={s.requireCustomerApproval} disabled={false} onChange={(v) => save({ requireCustomerApproval: v })} />
          <Switch title="شروع کار و تهیه قطعه بعد از پرداخت مشتری" sub="تا پرداختی ثبت نشده (یا رسید مشتری تأیید نشده)، پرونده به «در حال تعمیر» یا «منتظر قطعه» نمی‌رود."
            checked={s.requirePaymentBeforeWork} disabled={false} onChange={(v) => save({ requirePaymentBeforeWork: v })} />
          <Switch title="رسید کارت به کارت لازم باشد" sub="با هر پرداخت کارت به کارت باید عکس رسید بارگذاری شود؛ برای بقیه‌ی روش‌ها اختیاری است."
            checked={s.requireTransferReceipt} disabled={false} onChange={(v) => save({ requireTransferReceipt: v })} />
        </div>
      )}
      <SelectSheet open={pickIntake} title="دکمهٔ اصلی پذیرش" value={primary} items={INTAKE_PRIMARY}
        onClose={() => setPickIntake(false)}
        onSelect={(v) => { setPickIntake(false); if (v && v !== primary) save({ primaryIntake: v }); }} />
    </SubPage>
  );
}

type ShopTemplate = {
  key: string; title: string; defaultText: string; approvedText: string | null; status: string; pendingRequestId: string | null;
};

type SmsWalletInfo = { parts: number; salePricePerPartRial: number; valueRial: number };
type SmsOrderRow = {
  id: string; packageCode: string; quantity: number; baseAmountRial: number; taxRial: number; totalRial: number;
  parts: number; unitPriceRial: number; status: string; note: string | null; createdAt: string;
  reviewedAt: string | null; reviewNote: string | null;
};
type SmsCatalogPackage = { code: string; title: string; amountToman: number; isActive: boolean; sortOrder: number };
type ShopSmsCatalog = { taxRateBp: number; salePricePerPartRial: number; packages: SmsCatalogPackage[] };
const ORDER_STATUS: Record<string, string> = {
  pending: "در انتظار بررسی", approved: "تأیید شد", rejected: "رد شد",
};

function orderAmounts(pkg: SmsCatalogPackage, quantity: number, taxRateBp: number, salePricePerPartRial: number) {
  const q = Math.max(1, Math.min(20, quantity));
  const base = pkg.amountToman * 10 * q;
  const tax = taxRateBp <= 0 ? 0 : Math.floor((base * taxRateBp) / 10_000);
  const parts = salePricePerPartRial > 0 ? Math.floor(base / salePricePerPartRial) : 0;
  return { base, tax, total: base + tax, parts, quantity: q };
}

/** موجودی و درخواست شارژ با بسته — جدا از تنظیمات پیامک به مشتری. */
export function SmsCreditPage({ onBack, canCharge = true, canManageQueue = true }: {
  onBack: () => void;
  canCharge?: boolean;
  canManageQueue?: boolean;
}) {
  const { notify } = useFeedback();
  const [wallet, setWallet] = useState<SmsWalletInfo | null>(null);
  const [catalog, setCatalog] = useState<ShopSmsCatalog | null>(null);
  const [orders, setOrders] = useState<SmsOrderRow[] | null>(null);
  const [packageCode, setPackageCode] = useState<string | null>(null);
  const [quantity, setQuantity] = useState("1");
  const [orderNote, setOrderNote] = useState("");
  const [orderFile, setOrderFile] = useState<File | null>(null);
  const [draft, setDraft] = useState<{ file: File; url: string } | null>(null);
  const [busyOrder, setBusyOrder] = useState(false);
  const [receiptUrl, setReceiptUrl] = useState<string | null>(null);
  const [openingReceipt, setOpeningReceipt] = useState(false);
  const [pkgSheet, setPkgSheet] = useState(false);
  const fileRef = useRef<HTMLInputElement>(null);

  const reload = useCallback(() => {
    api<SmsWalletInfo>("/api/v1/sms/wallet").then(setWallet).catch(() => setWallet(null));
    if (!canCharge) {
      setCatalog(null);
      setOrders([]);
      return;
    }
    api<ShopSmsCatalog>("/api/v1/sms/catalog").then((c) => {
      setCatalog(c);
      setPackageCode((prev) => prev ?? c.packages[0]?.code ?? null);
    }).catch(() => setCatalog(null));
    api<SmsOrderRow[]>("/api/v1/sms/orders").then(setOrders).catch(() => setOrders([]));
  }, [canCharge]);

  useEffect(() => { reload(); }, [reload]);
  useEffect(() => () => {
    if (draft?.url) URL.revokeObjectURL(draft.url);
    if (receiptUrl) URL.revokeObjectURL(receiptUrl);
  }, [draft?.url, receiptUrl]);

  const selectedPkg = catalog?.packages.find((p) => p.code === packageCode) ?? null;
  const qtyNum = Number(toLatinDigits(quantity)) || 0;
  const amounts = selectedPkg && catalog
    ? orderAmounts(selectedPkg, qtyNum, catalog.taxRateBp, catalog.salePricePerPartRial)
  : null;
  const taxPercent = catalog ? catalog.taxRateBp / 100 : 10;

  const packageOptions = catalog?.packages.map((p) => ({ value: p.code, label: `${p.title} · ${formatNumber(p.amountToman)} تومان` })) ?? [];

  function pickReceipt(files: FileList | null) {
    const file = files?.[0];
    if (!file) return;
    if (draft?.url) URL.revokeObjectURL(draft.url);
    setDraft({ file, url: URL.createObjectURL(file) });
  }

  function cancelDraft() {
    if (draft?.url) URL.revokeObjectURL(draft.url);
    setDraft(null);
  }

  function confirmDraft() {
    if (!draft) return;
    setOrderFile(draft.file);
    cancelDraft();
  }

  async function submitOrder() {
    if (!orderFile || !packageCode || !amounts || amounts.parts < 1 || amounts.quantity < 1) return;
    setBusyOrder(true);
    try {
      const form = new FormData();
      const blob = await compress(orderFile, COMPRESS_RECEIPT);
      form.append("file", blob, "receipt.jpg");
      form.append("packageCode", packageCode);
      form.append("quantity", String(amounts.quantity));
      if (orderNote.trim()) form.append("note", orderNote.trim());
      await api("/api/v1/sms/orders", { body: form });
      notify("سفارش شارژ ثبت شد؛ پس از بررسی آرته اعتبار اضافه می‌شود.");
      setOrderNote(""); setOrderFile(null); setQuantity("1");
      reload();
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "ثبت سفارش انجام نشد", "error");
    } finally {
      setBusyOrder(false);
    }
  }

  async function openOrderReceipt(id: string) {
    if (openingReceipt) return;
    setOpeningReceipt(true);
    try {
      if (receiptUrl) URL.revokeObjectURL(receiptUrl);
      setReceiptUrl(URL.createObjectURL(await apiBlob(`/api/v1/sms/orders/${id}/receipt`)));
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "رسید باز نشد", "error");
    } finally {
      setOpeningReceipt(false);
    }
  }

  return (
    <SubPage title="شارژ پیامک" onBack={onBack}>
      {!wallet ? <Skeleton /> : (
        <>
          <div className="card">
            <p className="muted small">
              {canCharge
                ? "اعتبار پیامک همین کسب‌وکار برای پیامک مشتری و استاد مصرف می‌شود. بستهٔ شارژ را انتخاب کنید، رسید واریز را بفرستید تا آرته بررسی کند."
                : "موجودی و صف ارسال پیامک همین کسب‌وکار. برای ثبت سفارش شارژ از مالک بخواهید."}
            </p>
            <p>
              <span className="muted">موجودی فعلی:</span>{" "}
              <strong className="font-num">{formatNumber(wallet.parts)}</strong> پارت
              <span className="muted small"> · حدود {formatNumber(Math.round(wallet.valueRial / 10))} تومان</span>
            </p>
          </div>

          <SmsQueueSections canManageQueue={canManageQueue} />

          {canCharge && (
            <>
              <h3>سفارش شارژ</h3>
              <div className="card plain-form">
                {!catalog ? <Skeleton /> : catalog.packages.length === 0 ? (
                  <p className="muted">بستهٔ شارژ فعالی تعریف نشده؛ با پشتیبانی آرته تماس بگیرید.</p>
                ) : (
                  <>
                    <Field label="بستهٔ شارژ">
                      <SelectField label={selectedPkg?.title} placeholder="انتخاب بسته" onOpen={() => setPkgSheet(true)} />
                    </Field>
                    <Field label="تعداد بسته">
                      <NumberInput value={quantity} onChange={setQuantity} max={2} suffix="عدد" />
                    </Field>
                    {amounts && amounts.parts > 0 && (
                      <div className="card admin-facts" style={{ margin: 0 }}>
                        <p><span className="muted">مبلغ بسته:</span> <strong className="font-num">{formatNumber(Math.round(amounts.base / 10))}</strong> تومان</p>
                        <p><span className="muted">مالیات {formatNumber(taxPercent)}٪:</span> <strong className="font-num">{formatNumber(Math.round(amounts.tax / 10))}</strong> تومان</p>
                        <p><span className="muted">جمع کل واریز:</span> <strong className="font-num">{formatNumber(Math.round(amounts.total / 10))}</strong> تومان</p>
                        <p><span className="muted">معادل اعتبار:</span> <strong className="font-num">{formatNumber(amounts.parts)}</strong> پارت</p>
                      </div>
                    )}
                    <Field label="یادداشت (اختیاری)">
                      <input value={orderNote} onChange={(e) => setOrderNote(e.target.value)} maxLength={300} />
                    </Field>
                    <Field label="عکس رسید واریز">
                      <input ref={fileRef} type="file" accept="image/jpeg,image/png,image/webp" hidden disabled={busyOrder || !!draft}
                        onChange={(e) => { pickReceipt(e.target.files); e.target.value = ""; }} />
                      <button type="button" className="secondary block" disabled={busyOrder || !!draft}
                        onClick={() => fileRef.current?.click()}>
                        {orderFile ? "تغییر عکس رسید" : "انتخاب عکس رسید"}
                      </button>
                    </Field>
                    {orderFile && !draft && <p className="muted small">عکس انتخاب‌شده: {orderFile.name}</p>}
                    <button type="button" className="primary block" disabled={busyOrder || !orderFile || !amounts || amounts.parts < 1} aria-busy={busyOrder}
                      onClick={() => void submitOrder()}>
                      {busyOrder ? "در حال ثبت سفارش…" : "ثبت سفارش شارژ"}
                    </button>
                  </>
                )}
              </div>

              {orders && orders.length > 0 && (
                <>
                  <h3>سفارش‌های قبلی</h3>
                  <div className="settings-list">
                    {orders.map((o) => {
                      const title = catalog?.packages.find((p) => p.code === o.packageCode)?.title ?? o.packageCode;
                      return (
                        <div key={o.id} className="settings-row static">
                          <span className="settings-row-text">
                            <strong>{ORDER_STATUS[o.status] ?? o.status}</strong>
                            <span className="muted small">{title} × <span className="font-num">{formatNumber(o.quantity)}</span></span>
                            <span className="muted small font-num">جمع {formatNumber(Math.round(o.totalRial / 10))} تومان · {formatNumber(o.parts)} پارت</span>
                            {o.reviewNote && <span className="muted small">{o.reviewNote}</span>}
                          </span>
                          <button type="button" className="link" disabled={openingReceipt} aria-busy={openingReceipt}
                            onClick={() => void openOrderReceipt(o.id)}>رسید</button>
                        </div>
                      );
                    })}
                  </div>
                </>
              )}
            </>
          )}
        </>
      )}

      <SelectSheet open={pkgSheet} title="بستهٔ شارژ" items={packageOptions} value={packageCode}
        onSelect={(v) => { setPackageCode(v); setPkgSheet(false); }} onClose={() => setPkgSheet(false)} />

      <BottomSheet open={!!draft} title="تأیید عکس رسید" onClose={cancelDraft}>
        {draft && (
          <>
            <img className="receipt-image" src={draft.url} alt="پیش‌نمایش رسید" />
            <p className="hint">اگر درست است تأیید کنید؛ در غیر این صورت لغو کنید و دوباره انتخاب کنید.</p>
            <SheetOption label="تأیید این عکس" tone="primary" onClick={confirmDraft} />
            <SheetOption label="لغو" onClick={cancelDraft} />
          </>
        )}
      </BottomSheet>

      <BottomSheet open={!!receiptUrl} title="رسید واریز" onClose={() => {
        if (receiptUrl) URL.revokeObjectURL(receiptUrl);
        setReceiptUrl(null);
      }}>
        {receiptUrl && <img className="receipt-image" src={receiptUrl} alt="رسید واریز شارژ پیامک" />}
      </BottomSheet>
    </SubPage>
  );
}

export function CustomerPage({ onBack, onSaved }: { onBack: () => void; onSaved: () => void }) {
  const { s, save } = useBusinessSettings(onSaved);
  const { notify } = useFeedback();
  const [confirmSms, setConfirmSms] = useState(false);
  const [preview, setPreview] = useState<SmsKey | null>(null);
  const [delay, setDelay] = useState("");
  const [customDelay, setCustomDelay] = useState(false);
  const [templates, setTemplates] = useState<ShopTemplate[] | null>(null);
  const [requestKey, setRequestKey] = useState<string | null>(null);
  const [proposed, setProposed] = useState("");
  const [requestNote, setRequestNote] = useState("");
  const [busyReq, setBusyReq] = useState(false);
  useEffect(() => {
    api<{ templates: ShopTemplate[] }>("/api/v1/sms/templates").then((t) => setTemplates(t.templates)).catch(() => setTemplates(null));
  }, []);

  const previewText = (key: SmsKey) => {
    const fromApi = templates?.find((t) => t.key === key);
    return fromApi?.approvedText || fromApi?.defaultText || SMS_PATTERNS.find((p) => p.key === key)?.text || "";
  };

  async function submitChangeRequest() {
    if (!requestKey || !proposed.trim()) return;
    setBusyReq(true);
    try {
      await api(`/api/v1/sms/templates/${requestKey}/change-requests`, { body: { text: proposed, note: requestNote || undefined } });
      notify("درخواست تغییر متن ثبت شد؛ پس از تأیید آرته اعمال می‌شود.");
      setRequestKey(null); setProposed(""); setRequestNote("");
      setTemplates((await api<{ templates: ShopTemplate[] }>("/api/v1/sms/templates")).templates);
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "خطا", "error");
    } finally {
      setBusyReq(false);
    }
  }

  return (
    <SubPage title="پیامک و پیگیری مشتری" onBack={onBack}>
      {!s ? <Skeleton /> : (
        <>
          <p className="hint">هزینهٔ پیامک از اعتبار همین کسب‌وکار کم می‌شود. برای شارژ به تنظیمات → <strong>شارژ پیامک</strong> بروید.</p>
          <p className="hint">
            هر پرونده یک لینک اختصاصی دارد که مشتری بدون ورود، وضعیت کارش را در آن می‌بیند. لینک را از صفحه‌ی پرونده هم
            می‌توانید بفرستید (مثلاً در واتساپ).
          </p>
          <h3>پیامک به مشتری</h3>
          <div className="settings-list">
            <Switch title="ارسال پیامک به مشتری" sub="با نام تعمیرگاه، نام مشتری و لینک پیگیری. پیامک «ارسال دوباره‌ی لینک» از صفحه‌ی پرونده فرستاده می‌شود."
              link={{ label: "دیدن متن پیامک لینک", onClick: () => setPreview("case.link") }}
              checked={s.customerSmsEnabled} disabled={false} onChange={(v) => (v ? setConfirmSms(true) : save({ customerSmsEnabled: false }))} />
            <Switch title="هنگام پذیرش" link={{ label: "دیدن متن پیامک", onClick: () => setPreview("case.opened") }} sub="«… شما پذیرش شد و در نوبت کار قرار گرفت.»"
              checked={s.smsOnOpened} disabled={!s.customerSmsEnabled} onChange={(v) => save({ smsOnOpened: v })} />
            <Switch title="آماده‌ی تحویل" link={{ label: "دیدن متن پیامک", onClick: () => setPreview("case.ready") }} sub="«… شما آماده‌ی تحویل است.»"
              checked={s.smsOnReady} disabled={!s.customerSmsEnabled} onChange={(v) => save({ smsOnReady: v })} />
            {s.surveyEnabled && s.surveySendOn ? (
              <Switch title="هنگام تحویل" sub="به‌جای آن، پیامک نظرسنجی فرستاده می‌شود (پایین‌تر)."
                checked={false} disabled onChange={() => {}} />
            ) : (
              <Switch title="هنگام تحویل" link={{ label: "دیدن متن پیامک", onClick: () => setPreview("case.delivered") }} sub="«… شما تحویل شد.» همراه با لینک ضمانت و سابقه."
                checked={s.smsOnDelivered} disabled={!s.customerSmsEnabled} onChange={(v) => save({ smsOnDelivered: v })} />
            )}
            <Switch title="هنگام انتظار برای قطعه‌ی مشتری" sub="وقتی پرونده منتظر قطعه‌ای می‌ماند که مشتری می‌آورد، به او پیامک می‌رود."
              checked={s.smsOnWaitingPart} disabled={!s.customerSmsEnabled} onChange={(v) => save({ smsOnWaitingPart: v })} />
          </div>
          <h3>پیامک به استاد</h3>
          <div className="settings-list">
            <Switch title="وقتی کاری تمام شد" sub="برای همهٔ کسانی که مجوز مدیریت پرونده دارند پیامک می‌رود — مالک، مکانیک ارشد، و هر کسی که این مجوز را داشته باشد (نه فقط تعمیرکار معمولی)."
              checked={s.smsToMasterOnFinished} disabled={false} onChange={(v) => save({ smsToMasterOnFinished: v })} />
          </div>
          <h3>صفحه‌ی پیگیری مشتری</h3>
          <p className="hint">وضعیت فعلی، قول تحویل و نام و تلفن تعمیرگاه همیشه نشان داده می‌شود.</p>
          <div className="settings-list">
            <Switch title="همه‌ی مراحل کار" sub="هر مرحله با ساعتش؛ خاموش: فقط وضعیت فعلی."
              checked={s.trackShowStages} disabled={false} onChange={(v) => save({ trackShowStages: v })} />
            <Switch title="کالا و کارها" sub="فهرست کالاهای مصرف‌شده و اجرت‌ها (قیمت خرید هیچ‌وقت نشان داده نمی‌شود)."
              checked={s.trackShowItems} disabled={false} onChange={(v) => save({ trackShowItems: v })} />
            <Switch title="مبلغ‌ها" sub="جمع، پرداخت‌شده و مانده‌ی حساب."
              checked={s.trackShowAmounts} disabled={false} onChange={(v) => save({ trackShowAmounts: v })} />
            <Switch title="عکس‌های جدید را مشتری هم ببیند" sub="پیش‌فرض هنگام گرفتن عکس؛ برای هر عکس در پرونده جدا هم قابل تغییر است."
              checked={s.photosVisibleByDefault} disabled={false} onChange={(v) => save({ photosVisibleByDefault: v })} />
          </div>

          {s.surveyEnabled && (
            <>
          <h3>نظرسنجی رضایت مشتری</h3>
              <p className="hint">
                بعد از تحویل، یک پیامک کوتاه با لینک نظرسنجی برای مشتری فرستاده می‌شود (فقط بین ساعت ۸ تا ۲۳). نظر مشتری در پرونده،
                زنگوله‌ی اعلان و گزارش‌ها می‌آید و رضایت پایین در خانه نشان داده می‌شود.
              </p>
              <div className="settings-list">
                <Switch title="ارسال نظرسنجی بعد از تحویل" sub="مشتری از لینک پیگیری هم می‌تواند نظر بدهد."
                  link={{ label: "دیدن متن پیامک", onClick: () => setPreview("survey.request") }}
                  checked={s.surveySendOn} disabled={false} onChange={(v) => save({ surveySendOn: v })} />
                <div className="setting-row block">
                  <span><strong>چه مدت بعد از تحویل؟</strong><span className="muted small">الان: {delayText(s.surveyDelayMinutes)} بعد از تحویل (فقط ساعت ۸ تا ۲۳).</span></span>
                  <div className="chips" role="radiogroup" aria-label="زمان ارسال نظرسنجی">
                    {SURVEY_DELAYS.map(([m, label]) => (
                      <button type="button" key={m} role="radio" aria-checked={!customDelay && s.surveyDelayMinutes === m} disabled={!s.surveySendOn}
                        className={`chip-button${!customDelay && s.surveyDelayMinutes === m ? " active" : ""}`}
                        onClick={() => { setCustomDelay(false); save({ surveyDelayMinutes: m }); }}>{label}</button>
                    ))}
                    <button type="button" role="radio" aria-checked={customDelay || !SURVEY_DELAYS.some(([m]) => m === s.surveyDelayMinutes)} disabled={!s.surveySendOn}
                      className={`chip-button${customDelay || !SURVEY_DELAYS.some(([m]) => m === s.surveyDelayMinutes) ? " active" : ""}`}
                      onClick={() => { setCustomDelay(true); setDelay(String(s.surveyDelayMinutes)); }}>دلخواه</button>
                  </div>
                  {customDelay && (
                    <form className="delay-form" onSubmit={(e) => {
                      e.preventDefault();
                      const m = Number(delay);
                      if (m >= 5 && m <= 4320) { save({ surveyDelayMinutes: m }); setCustomDelay(false); }
                    }}>
                      <Field label="چند دقیقه بعد از تحویل؟ (۵ تا ۴۳۲۰)"
                        error={delay && (Number(delay) < 5 || Number(delay) > 4320) ? "بین ۵ دقیقه تا ۷۲ ساعت (۴۳۲۰ دقیقه)." : undefined}>
                        <NumberInput value={delay} onChange={setDelay} max={4} suffix="دقیقه" autoFocus />
                      </Field>
                      <button type="submit" className="primary" disabled={!delay || Number(delay) < 5 || Number(delay) > 4320}>ثبت</button>
                    </form>
                  )}
                </div>
                <div className="setting-row block">
                  <span><strong>رضایت پایین یعنی کمتر از چند ستاره؟</strong>
                    <span className="muted small">اگر میانگین امتیاز کمتر از {formatNumber(s.surveyAlertBelow)} باشد اعلان می‌آید و پرونده در خانه در «رضایت پایین مشتری» می‌ماند تا پیگیری شود.</span></span>
                  <div className="chips" role="radiogroup" aria-label="حد رضایت پایین">
                    {[2, 3, 4, 5].map((n) => (
                      <button type="button" key={n} role="radio" aria-checked={s.surveyAlertBelow === n}
                        className={`chip-button${s.surveyAlertBelow === n ? " active" : ""}`} onClick={() => save({ surveyAlertBelow: n })}>
                        کمتر از {formatNumber(n)}{n === 3 ? " (پیش‌فرض)" : ""}
                      </button>
                    ))}
                  </div>
                </div>
              </div>
            </>
          )}
          <h3>متن پیامک‌ها</h3>
          <p className="muted small">متن را خودتان ذخیره نمی‌کنید؛ پیش‌نمایش سیستم را ببینید و اگر لازم بود «درخواست تغییر متن» بفرستید تا آرته تأیید کند.</p>
          <div className="settings-list">
            {(templates ?? SMS_PATTERNS.map((p) => ({ key: p.key, title: p.title, defaultText: p.text, approvedText: null, status: "default", pendingRequestId: null }))).map((t) => (
              <button key={t.key} type="button" className="settings-row" onClick={() => setPreview(t.key as SmsKey)}>
                <span className="settings-row-text">
                  <strong>{t.title}</strong>
                  <span className="muted small">{t.pendingRequestId ? "در انتظار تأیید آرته" : t.approvedText ? "متن تأییدشده‌ی شعبه" : "متن سیستم"}</span>
                </span>
                <span className="muted" aria-hidden="true">‹</span>
              </button>
            ))}
          </div>
        </>
      )}
      <BottomSheet open={!!preview} title={SMS_PATTERNS.find((p) => p.key === preview)?.title ?? "متن پیامک"} onClose={() => setPreview(null)}>
        {preview && s && (
          <>
            <div className="sms-preview" dir="rtl">
              {fillSms(previewText(preview), {
                shop: s.name, name: "سیما کریمی",
                vehicle: s.businessType === "motorcycle_repair" ? "موتور هوندا CG 125" : "خودرو پژو ۲۰۶",
                code: "k7m2q9xd4p",
              })}
            </div>
            <p className="hint">نمونه با نام نمونه‌ی مشتری و وسیله؛ در پیامک واقعی نام مشتری، وسیله و لینک همان پرونده می‌آید.</p>
            <SheetOption label="درخواست تغییر متن" onClick={() => {
              const t = templates?.find((x) => x.key === preview);
              setProposed(t?.approvedText || t?.defaultText || previewText(preview));
              setRequestNote("");
              setRequestKey(preview);
              setPreview(null);
            }} />
          </>
        )}
      </BottomSheet>
      <BottomSheet open={!!requestKey} title="درخواست تغییر متن" onClose={() => setRequestKey(null)}>
        <Field label="متن پیشنهادی">
          <textarea className="sms-text" value={proposed} maxLength={400} onChange={(e) => setProposed(e.target.value)} rows={6} />
        </Field>
        <Field label="توضیح برای آرته (اختیاری)">
          <textarea value={requestNote} maxLength={500} onChange={(e) => setRequestNote(e.target.value)} rows={3} />
        </Field>
        <SheetOption label={busyReq ? "در حال ارسال…" : "ارسال درخواست"} disabled={busyReq || !proposed.trim()} onClick={() => void submitChangeRequest()} />
        <SheetOption label="انصراف" onClick={() => setRequestKey(null)} />
      </BottomSheet>
      <BottomSheet open={confirmSms} title="ارسال پیامک به مشتری روشن شود؟" onClose={() => setConfirmSms(false)}>
        <p>
          با روشن کردن این گزینه، در مرحله‌هایی که پایین‌تر روشن کرده‌اید (پذیرش، آماده‌ی تحویل، تحویل) برای مشتری پیامک
          فرستاده می‌شود و هزینه‌ی هر پیامک از اعتبار پیامک کم می‌شود.
        </p>
        <SheetOption label="بله، روشن شود" tone="primary" onClick={() => { setConfirmSms(false); save({ customerSmsEnabled: true }); }} />
        <SheetOption label="انصراف" onClick={() => setConfirmSms(false)} />
      </BottomSheet>
    </SubPage>
  );
}

/* ───────── appearance ───────── */

export function AppearancePage({ onBack, applyTheme }: { onBack: () => void; applyTheme: (t: string) => void }) {
  const [theme, setTheme] = useState(() => document.documentElement.dataset.theme ?? "light");
  const pick = (t: string) => { applyTheme(t); setTheme(t); };
  return (
    <SubPage title="ظاهر" onBack={onBack}>
      <div className="segmented wide" role="radiogroup" aria-label="تم">
        <button type="button" role="radio" aria-checked={theme === "light"} className={theme === "light" ? "on" : ""} onClick={() => pick("light")}>روشن</button>
        <button type="button" role="radio" aria-checked={theme === "dark"} className={theme === "dark" ? "on" : ""} onClick={() => pick("dark")}>تیره</button>
      </div>
      <p className="hint">در روز و نور زیاد تعمیرگاه، حالت روشن خواناتر است.</p>
    </SubPage>
  );
}

/* ───────── staff ───────── */

type StaffRow = {
  id: string; mobile: string; username: string | null; hasPassword: boolean; displayName: string | null; role: string; isActive: boolean;
  fixedMonthlyRials: number | null; commissionType: string; commissionPercent: number | null;
  commissionFixedRials: number | null; commissionBase: string; surveyNotify: boolean;
  employmentStartedOn: string; employmentEndedOn: string | null;
  mentorId: string | null; permissions: string[];
};

const COMMISSION_BASES: { value: string; label: string; hint: string }[] = [
  { value: "case_total", label: "کل مبلغ پرونده", hint: "کالا + اجرت و خدمات" },
  { value: "labor", label: "فقط اجرت و خدمات", hint: "بدون کالا" },
  { value: "labor_plus_parts_profit", label: "اجرت + سود کالا", hint: "فروش کالا منهای خرید آن" },
];
const tomanDigits = (rials: number | null | undefined) => (rials ? String(Math.round(rials / 10)) : "");

type WorkTypePayRow = {
  catalogKey: string; titleFa: string; commissionType: string; commissionPercent: number | null;
  commissionFixedRials: number | null; commissionBase: string;
};

/** Pay settings for one staff member: fixed monthly salary and/or a commission per delivered case. */
function StaffSheet({ row, seniors, surveyEnabled, offeredServiceKeys, onClose, onSaved, onDocs }: {
  onDocs?: (row: StaffRow) => void;
  row: StaffRow | null; seniors: StaffRow[]; surveyEnabled: boolean; offeredServiceKeys?: string[] | null; onClose: () => void; onSaved: () => void;
}) {
  const { notify } = useFeedback();
  const [name, setName] = useState("");
  const [role, setRole] = useState("technician");
  const [salary, setSalary] = useState("");
  const [mentorId, setMentorId] = useState("");
  const [seesProfit, setSeesProfit] = useState(false);
  const [employedFrom, setEmployedFrom] = useState("");
  const [employedUntil, setEmployedUntil] = useState("");
  const [type, setType] = useState("none");
  const [percent, setPercent] = useState("");
  const [fixed, setFixed] = useState("");
  const [base, setBase] = useState("case_total");
  const [surveyNotify, setSurveyNotify] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [username, setUsername] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [repeat, setRepeat] = useState("");
  const [credErrors, setCredErrors] = useState<Record<string, string>>({});
  const [credBusy, setCredBusy] = useState(false);
  const [workPays, setWorkPays] = useState<WorkTypePayRow[] | null>(null);
  const [editKey, setEditKey] = useState<string | null>(null);
  const [wtType, setWtType] = useState("none");
  const [wtPercent, setWtPercent] = useState("");
  const [wtFixed, setWtFixed] = useState("");
  const [wtBase, setWtBase] = useState("case_total");
  const [wtBusy, setWtBusy] = useState(false);
  const [wtError, setWtError] = useState<string | null>(null);

  const offered = (offeredServiceKeys ?? []).filter((k) => CATALOG_SERVICES.some((s) => s.key === k));

  useEffect(() => {
    if (!row) return;
    setUsername(row.username ?? "");
    setNewPassword("");
    setRepeat("");
    setCredErrors({});
    setName(row.displayName ?? "");
    setRole(row.role);
    setMentorId(row.mentorId ?? "");
    setSeesProfit(row.permissions.includes("reports.profit"));
    setSalary(tomanDigits(row.fixedMonthlyRials));
    setEmployedFrom(row.employmentStartedOn?.slice(0, 10) ?? "");
    setEmployedUntil(row.employmentEndedOn?.slice(0, 10) ?? "");
    setType(row.commissionType || "none");
    setPercent(row.commissionPercent != null ? String(row.commissionPercent) : "");
    setFixed(tomanDigits(row.commissionFixedRials));
    setBase(row.commissionBase || "case_total");
    setSurveyNotify(row.surveyNotify);
    setError(null);
    setEditKey(null);
    setWorkPays(null);
    api<WorkTypePayRow[]>(`/api/v1/staff/${row.id}/work-type-pays`)
      .then(setWorkPays)
      .catch(() => setWorkPays([]));
  }, [row]);

  const pct = Number(percent || 0);
  // Worked example: parts sold 3,000,000 (bought 2,500,000) + labor 1,000,000 toman.
  const exampleBase = base === "labor" ? 1_000_000 : base === "labor_plus_parts_profit" ? 1_500_000 : 4_000_000;
  const example = type === "percent" ? Math.round((exampleBase * pct) / 100) : type === "fixed_per_case" ? Number(fixed || 0) : 0;

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!row || busy) return;
    if (type === "percent" && !(pct > 0 && pct <= 100)) { setError("درصد باید بین ۱ تا ۱۰۰ باشد."); return; }
    if (type === "fixed_per_case" && !fixed) { setError("مبلغ ثابت هر پرونده را بنویسید."); return; }
    setBusy(true);
    try {
      const body: Record<string, unknown> = {
        displayName: name.trim(), fixedMonthlyRials: Number(salary || 0) * 10,
        commissionType: type, commissionBase: base,
        commissionFixedRials: Number(fixed || 0) * 10,
      };
      if (employedFrom) body.employmentStartedOn = employedFrom;
      if (employedUntil) body.employmentEndedOn = employedUntil;
      else body.clearEmploymentEndedOn = true;
      if (surveyEnabled) body.surveyNotify = surveyNotify;
      if (type === "percent") body.commissionPercent = pct;
      if (row.role !== "owner") body.role = role;
      if (row.role !== "owner" && role === "supervisor") {
        // Keep what he already has; a change of role starts from that role's defaults.
        const base = row.role === "supervisor" ? row.permissions : SUPERVISOR_DEFAULTS;
        body.permissions = [...base.filter((p) => p !== "reports.profit"), ...(seesProfit ? ["reports.profit"] : [])];
      }
      if (role === "apprentice") {
        if (mentorId) body.mentorId = mentorId;
        else body.clearMentor = true;
      }
      await api(`/api/v1/staff/${row.id}`, { method: "PATCH", body });
      notify("ذخیره شد");
      onSaved();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "خطا");
    } finally {
      setBusy(false);
    }
  }

  /** The manager sets or resets the member's sign-in name / password; every session of that person ends when a password changes. */
  async function saveCredentials() {
    if (!row || credBusy) return;
    if (newPassword && newPassword !== repeat) { setCredErrors({ repeat: "تکرار رمز یکسان نیست." }); return; }
    const body: Record<string, string> = {};
    if (username.trim() && username.trim().toLowerCase() !== (row.username ?? "")) body.username = username.trim();
    if (newPassword) body.newPassword = newPassword;
    if (!body.username && !body.newPassword) { setCredErrors({ newPassword: "رمز جدید یا نام کاربری تازه را بنویسید." }); return; }
    setCredBusy(true);
    try {
      await api(`/api/v1/staff/${row.id}/credentials`, { method: "PUT", body });
      notify(body.newPassword ? "رمز عبور تغییر کرد" : "نام کاربری ذخیره شد");
      onSaved();
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setCredErrors(Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k, v[0] ?? ""])));
      else setCredErrors({ newPassword: err instanceof ApiError ? err.message : "خطا" });
    } finally {
      setCredBusy(false);
    }
  }

  async function toggleActive() {
    if (!row) return;
    setBusy(true);
    try {
      await api(`/api/v1/staff/${row.id}`, { method: "PATCH", body: { isActive: !row.isActive } });
      notify(row.isActive ? "غیرفعال شد" : "فعال شد");
      onSaved();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "خطا");
    } finally {
      setBusy(false);
    }
  }

  return (
    <BottomSheet open={!!row} title={row ? `ویرایش ${row.displayName ?? row.mobile}` : "ویرایش همکار"} onClose={onClose}>
      {row && (<>
        {onDocs && row.role !== "owner" && (
          <div className="settings-list">
            <button type="button" className="settings-row" onClick={() => onDocs(row)}>
              <span className="settings-row-text"><span>مدارک و سفته</span></span>
              <span className="muted" aria-hidden="true">‹</span>
            </button>
          </div>
        )}
        <form onSubmit={save} noValidate>
          <Field label="نام در این شعبه"><input value={name} onChange={(e) => setName(e.target.value)} maxLength={80} /></Field>
          <Field label="شماره تماس (قابل ویرایش نیست)">
            <input dir="ltr" className="font-num" value={row.mobile} readOnly aria-readonly="true" />
          </Field>
          {row.role !== "owner" && (
            <Field label="نقش">
              <select value={role} onChange={(e) => setRole(e.target.value)}>
                <option value="technician">مکانیک: پذیرش و کار روی پرونده‌های خودش</option>
                <option value="supervisor">مکانیک ارشد: همه‌ی پرونده‌ها، تأیید و گزارش‌ها</option>
                <option value="apprentice">کارآموز: کارهای سپرده‌شده + دیدن پرونده‌های ارشدش</option>
              </select>
            </Field>
          )}
          {row.role !== "owner" && role === "supervisor" && (
            <label className="check">
              <input type="checkbox" checked={seesProfit} onChange={(e) => setSeesProfit(e.target.checked)} />
              <span>قیمت خرید، سود و بیعانه‌ها را ببیند</span>
            </label>
          )}
          {row.role !== "owner" && role === "apprentice" && <MentorField value={mentorId} seniors={seniors} onChange={setMentorId} />}
          <Field label="حقوق ثابت ماهانه (اختیاری)"><NumberInput value={salary} onChange={setSalary} max={11} suffix="تومان" /></Field>
          <Field label="شروع همکاری (برای سهم روزشمار حقوق)">
            <JalaliDateField value={employedFrom} onChange={setEmployedFrom} />
          </Field>
          <Field label="پایان همکاری (اختیاری)">
            <JalaliDateField value={employedUntil} onChange={setEmployedUntil} allowEmpty emptyLabel="هنوز مشغول است" />
          </Field>

          <span className="label">پورسانت هر پرونده تحویل‌شده</span>
          <div className="segmented wide" role="radiogroup" aria-label="نوع پورسانت">
            {[["none", "ندارد"], ["percent", "درصدی"], ["fixed_per_case", "مبلغ ثابت"]].map(([v, l]) => (
              <button type="button" key={v} role="radio" aria-checked={type === v} className={type === v ? "on" : ""} onClick={() => setType(v)}>{l}</button>
            ))}
          </div>
          {type === "percent" && (
            <>
              <Field label="درصد">
                <input inputMode="decimal" dir="ltr" className="font-num" value={percent}
                  onChange={(e) => setPercent(toLatinDigits(e.target.value).replace(/[٫،,]/g, ".").replace(/[^\d.]/g, "").slice(0, 5))} />
              </Field>
              <span className="label">درصد از چه مبلغی؟</span>
              <div className="choice-list" role="radiogroup" aria-label="مبنای پورسانت">
                {COMMISSION_BASES.map((b) => (
                  <button type="button" key={b.value} role="radio" aria-checked={base === b.value} className={`choice${base === b.value ? " on" : ""}`} onClick={() => setBase(b.value)}>
                    <span>{b.label}</span><span className="muted small">{b.hint}</span>
                  </button>
                ))}
              </div>
            </>
          )}
          {type === "fixed_per_case" && (
            <Field label="مبلغ برای هر پرونده"><NumberInput value={fixed} onChange={setFixed} max={11} suffix="تومان" /></Field>
          )}
          {type !== "none" && (
            <p className="hint">
              مثال: پرونده‌ای با <span className="font-num">۳٬۰۰۰٬۰۰۰</span> تومان کالا (سود <span className="font-num">۵۰۰٬۰۰۰</span>) و <span className="font-num">۱٬۰۰۰٬۰۰۰</span> تومان اجرت
              ← سهم این همکار <strong className="font-num">{formatNumber(example)}</strong> تومان.
            </p>
          )}
          {offered.length > 0 && (
            <fieldset className="cred-box">
              <legend>توافق جدا برای هر نوع کار</legend>
              <p className="hint">اگر برای یک خدمت کاتالوگ تنظیم نشود، همان پورسانت پیش‌فرض بالا اعمال می‌شود. تغییر اینجا سوابق قبلی را عوض نمی‌کند.</p>
              {!workPays ? <Skeleton /> : (
                <div className="settings-list">
                  {offered.map((key) => {
                    const meta = CATALOG_SERVICES.find((s) => s.key === key)!;
                    const override = workPays.find((w) => w.catalogKey === key);
                    const summary = override
                      ? (override.commissionType === "percent"
                        ? `${formatNumber(override.commissionPercent ?? 0)}٪`
                        : override.commissionType === "fixed_per_case"
                          ? `${formatNumber(Math.round((override.commissionFixedRials ?? 0) / 10))} تومان`
                          : "بدون پورسانت")
                      : "پیش‌فرض همکار";
                    return (
                      <button type="button" key={key} className="settings-row" onClick={() => {
                        setEditKey(key);
                        setWtType(override?.commissionType ?? "none");
                        setWtPercent(override?.commissionPercent != null ? String(override.commissionPercent) : "");
                        setWtFixed(tomanDigits(override?.commissionFixedRials ?? null));
                        setWtBase(override?.commissionBase ?? "case_total");
                        setWtError(null);
                      }}>
                        <span className="settings-row-text">
                          <span>{meta.titleFa}</span>
                          <span className="muted small">{summary}</span>
                        </span>
                        <span className="muted" aria-hidden="true">‹</span>
                      </button>
                    );
                  })}
                </div>
              )}
              {editKey && (
                <div className="plain-form" style={{ marginTop: 12 }}>
                  <p className="muted small">{CATALOG_SERVICES.find((s) => s.key === editKey)?.titleFa}</p>
                  <div className="segmented wide" role="radiogroup" aria-label="نوع پورسانت این خدمت">
                    {[["none", "ندارد"], ["percent", "درصدی"], ["fixed_per_case", "مبلغ ثابت"]].map(([v, l]) => (
                      <button type="button" key={v} role="radio" aria-checked={wtType === v} className={wtType === v ? "on" : ""} onClick={() => setWtType(v)}>{l}</button>
                    ))}
                  </div>
                  {wtType === "percent" && (
                    <>
                      <Field label="درصد">
                        <input inputMode="decimal" dir="ltr" className="font-num" value={wtPercent}
                          onChange={(e) => setWtPercent(toLatinDigits(e.target.value).replace(/[٫،,]/g, ".").replace(/[^\d.]/g, "").slice(0, 5))} />
                      </Field>
                      <span className="label">مبنای محاسبه</span>
                      <div className="choice-list" role="radiogroup" aria-label="مبنای این خدمت">
                        {COMMISSION_BASES.map((b) => (
                          <button type="button" key={b.value} role="radio" aria-checked={wtBase === b.value} className={`choice${wtBase === b.value ? " on" : ""}`} onClick={() => setWtBase(b.value)}>
                            <span>{b.label}</span>
                          </button>
                        ))}
                      </div>
                    </>
                  )}
                  {wtType === "fixed_per_case" && (
                    <Field label="مبلغ ثابت این خدمت"><NumberInput value={wtFixed} onChange={setWtFixed} max={11} suffix="تومان" /></Field>
                  )}
                  {wtError && <span className="error" role="alert">{wtError}</span>}
                  <div className="row-actions">
                    <button type="button" className="primary" disabled={wtBusy} aria-busy={wtBusy} onClick={async () => {
                      if (!row || !editKey || wtBusy) return;
                      const pctN = Number(wtPercent || 0);
                      if (wtType === "percent" && !(pctN > 0 && pctN <= 100)) { setWtError("درصد باید بین ۱ تا ۱۰۰ باشد."); return; }
                      if (wtType === "fixed_per_case" && !wtFixed) { setWtError("مبلغ ثابت را بنویسید."); return; }
                      setWtBusy(true);
                      try {
                        const body: Record<string, unknown> = { commissionType: wtType, commissionBase: wtBase };
                        if (wtType === "percent") body.commissionPercent = pctN;
                        if (wtType === "fixed_per_case") body.commissionFixedRials = Number(wtFixed || 0) * 10;
                        const saved = await api<WorkTypePayRow>(`/api/v1/staff/${row.id}/work-type-pays/${encodeURIComponent(editKey)}`, { method: "PUT", body });
                        setWorkPays((prev) => {
                          const list = [...(prev ?? []).filter((w) => w.catalogKey !== editKey), saved];
                          return list.sort((a, b) => a.catalogKey.localeCompare(b.catalogKey));
                        });
                        setEditKey(null);
                        notify("توافق خدمت ذخیره شد");
                      } catch (err) {
                        setWtError(err instanceof ApiError ? err.message : "خطا");
                      } finally {
                        setWtBusy(false);
                      }
                    }}>{wtBusy ? "در حال ذخیره…" : "ذخیرهٔ این خدمت"}</button>
                    {workPays?.some((w) => w.catalogKey === editKey) && (
                      <button type="button" disabled={wtBusy} onClick={async () => {
                        if (!row || !editKey || wtBusy) return;
                        setWtBusy(true);
                        try {
                          await api(`/api/v1/staff/${row.id}/work-type-pays/${encodeURIComponent(editKey)}`, { method: "DELETE" });
                          setWorkPays((prev) => (prev ?? []).filter((w) => w.catalogKey !== editKey));
                          setEditKey(null);
                          notify("به پیش‌فرض برگشت");
                        } catch (err) {
                          setWtError(err instanceof ApiError ? err.message : "خطا");
                        } finally {
                          setWtBusy(false);
                        }
                      }}>حذف توافق (برگشت به پیش‌فرض)</button>
                    )}
                    <button type="button" disabled={wtBusy} onClick={() => setEditKey(null)}>انصراف</button>
                  </div>
                </div>
              )}
            </fieldset>
          )}
          {surveyEnabled && (
            <div className="settings-list">
              <Switch title="اعلان نظر مشتری" disabled={false} checked={surveyNotify} onChange={setSurveyNotify}
                sub={row.role === "technician" ? "وقتی مشتری برای کار این همکار نظر داد، در زنگوله‌اش می‌بیند." : "هر نظری که مشتری‌ها می‌دهند، در زنگوله‌اش می‌بیند."} />
            </div>
          )}
          {error && <span className="error" role="alert">{error}</span>}
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
          {row.role !== "owner" && (
            <fieldset className="cred-box">
              <legend>ورود با رمز عبور</legend>
              <p className="hint">{row.hasPassword ? "این همکار رمز دارد. رمز تازه که بگذارید، همه‌ی دستگاه‌هایش خارج می‌شوند." : "این همکار هنوز رمز ندارد؛ با کد پیامکی وارد می‌شود. می‌توانید برایش رمز بگذارید."}</p>
              <Field label="نام کاربری (اختیاری؛ شماره موبایل همیشه کار می‌کند)" error={credErrors.username}>
                <input dir="ltr" autoComplete="off" value={username} maxLength={40} onChange={(e) => setUsername(e.target.value)} />
              </Field>
              <Field label={row.hasPassword ? "رمز جدید" : "رمز عبور (حداقل ۱۰ کاراکتر)"} error={credErrors.newPassword}>
                <input type="password" dir="ltr" autoComplete="new-password" value={newPassword} maxLength={200} onChange={(e) => setNewPassword(e.target.value)} />
              </Field>
              <Field label="تکرار رمز" error={credErrors.repeat}>
                <input type="password" dir="ltr" autoComplete="new-password" value={repeat} maxLength={200} onChange={(e) => setRepeat(e.target.value)} />
              </Field>
              <button type="button" disabled={credBusy} aria-busy={credBusy} onClick={saveCredentials}>
                {credBusy ? "در حال ذخیره…" : row.hasPassword ? "تغییر رمز عبور" : "ثبت رمز عبور"}
              </button>
            </fieldset>
          )}
          {row.role !== "owner" && (
            <button type="button" disabled={busy} onClick={toggleActive}>
              {row.isActive ? "غیرفعال کردن همکار" : "فعال کردن دوباره"}
            </button>
          )}
        </form>
      </>)}
    </BottomSheet>
  );
}

const SUPERVISOR_DEFAULTS = ["cases.create", "cases.assign", "cases.view_all", "cases.work", "cases.intake", "reports.view"];

/** An apprentice sees his senior's cases, read-only. */
function MentorField({ value, seniors, onChange }: { value: string; seniors: StaffRow[]; onChange: (v: string) => void }) {
  const [open, setOpen] = useState(false);
  const chosen = seniors.find((s) => s.id === value);
  return (
    <div className="field">
      <span className="label">مکانیک ارشدِ این کارآموز</span>
      <SelectField label={chosen ? chosen.displayName ?? chosen.mobile : undefined} placeholder="بدون ارشد" onOpen={() => setOpen(true)} />
      <SelectSheet open={open} title="مکانیک ارشد" value={value || null} noneLabel="بدون ارشد"
        items={seniors.map((s) => ({ value: s.id, label: s.displayName ?? s.mobile, hint: ROLE_NAMES[s.role] ?? s.role }))}
        onClose={() => setOpen(false)} onSelect={(v) => { onChange(v ?? ""); setOpen(false); }} />
      <span className="hint">پرونده‌هایی که مسئولشان این شخص است را فقط می‌بیند؛ مبلغ‌ها را نمی‌بیند.</span>
    </div>
  );
}

function payText(s: StaffRow) {
  const parts: string[] = [];
  if (s.fixedMonthlyRials) parts.push(`حقوق ${formatNumber(Math.round(s.fixedMonthlyRials / 10))} تومان`);
  if (s.commissionType === "percent" && s.commissionPercent) parts.push(`${formatNumber(s.commissionPercent)}٪ از ${COMMISSION_BASES.find((b) => b.value === s.commissionBase)?.label ?? ""}`);
  if (s.commissionType === "fixed_per_case" && s.commissionFixedRials) parts.push(`${formatNumber(Math.round(s.commissionFixedRials / 10))} تومان هر پرونده`);
  return parts.join(" · ");
}

export function StaffPage({ onBack, canEditDocs = false, surveyEnabled = false, offeredServiceKeys = null }: { onBack: () => void; canEditDocs?: boolean; surveyEnabled?: boolean; offeredServiceKeys?: string[] | null }) {
  const { notify } = useFeedback();
  const [rows, setRows] = useState<StaffRow[] | null>(null);
  const [mobile, setMobile] = useState("");
  const [name, setName] = useState("");
  const [role, setRole] = useState("technician");
  const [newMentor, setNewMentor] = useState("");
  const [newUsername, setNewUsername] = useState("");
  const [password, setPassword] = useState("");
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [editing, setEditing] = useState<StaffRow | null>(null);
  const [docsOf, setDocsOf] = useState<StaffRow | null>(null);
  const [adding, setAdding] = useState(false);

  const load = useCallback(async () => setRows(await api<StaffRow[]>("/api/v1/staff")), []);
  useEffect(() => { load().catch(() => setRows([])); }, [load]);

  async function add(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    try {
      const body: Record<string, string> = { mobile, displayName: name, role };
      if (newUsername.trim()) body.username = newUsername.trim();
      if (password) body.password = password;
      if (role === "apprentice" && newMentor) body.mentorId = newMentor;
      await api("/api/v1/staff", { body });
      setNewMentor("");
      setMobile("");
      setName("");
      setNewUsername("");
      setPassword("");
      setFieldErrors({});
      setError(null);
      setAdding(false);
      notify("همکار اضافه شد");
      await load();
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fields).length > 0) setFieldErrors(Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k, v[0] ?? ""])));
      setError(err instanceof ApiError ? err.message : "خطا");
    } finally {
      setBusy(false);
    }
  }


  const seniors = (rows ?? []).filter((r) => r.isActive && (r.role === "owner" || r.role === "supervisor"));

  if (docsOf) return (
    <SubPage title={`مدارک ${docsOf.displayName ?? docsOf.mobile}`} onBack={() => setDocsOf(null)} backLabel="کارکنان">
      <PersonDocs person={{ membershipId: docsOf.id }} canWrite />
    </SubPage>
  );

  return (
    <SubPage title="کارکنان و دسترسی‌ها" onBack={onBack}>
      {!rows ? <Skeleton /> : (
        <div className="settings-list">
          {rows.map((s) => (
            <button type="button" key={s.id} className={`settings-row${s.isActive ? "" : " inactive"}`} onClick={() => setEditing(s)}>
              <span className="settings-row-text">
                <span>{s.displayName ?? s.mobile}</span>
                <span className="muted small">{ROLE_NAMES[s.role] ?? s.role}{s.isActive ? "" : " · غیرفعال"}</span>
                {payText(s) && <span className="muted small">{payText(s)}</span>}
              </span>
              <span className="muted" aria-hidden="true">‹</span>
            </button>
          ))}
        </div>
      )}
      <StaffSheet row={editing} seniors={seniors} surveyEnabled={surveyEnabled} offeredServiceKeys={offeredServiceKeys} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); load(); }}
        onDocs={canEditDocs ? (r) => { setEditing(null); setDocsOf(r); } : undefined} />
      {!adding ? <button type="button" className="primary block" onClick={() => setAdding(true)}>+ افزودن همکار</button> : <>
      <h3>افزودن همکار</h3>
      <form className="plain-form" onSubmit={add}>
        <Field label="شماره موبایل" error={fieldErrors.mobile ?? (Object.keys(fieldErrors).length === 0 ? error : null)}><MobileInput value={mobile} onChange={setMobile} /></Field>
        <Field label="نام"><input value={name} onChange={(e) => setName(e.target.value)} maxLength={80} /></Field>
        <Field label="نقش">
          <select value={role} onChange={(e) => setRole(e.target.value)}>
            <option value="technician">مکانیک: پذیرش و کار روی پرونده‌های خودش</option>
            <option value="supervisor">مکانیک ارشد: همه‌ی پرونده‌ها، تأیید و گزارش‌ها</option>
            <option value="apprentice">کارآموز: کارهای سپرده‌شده + دیدن پرونده‌های ارشدش</option>
          </select>
        </Field>
        {role === "apprentice" && <MentorField value={newMentor} seniors={seniors} onChange={setNewMentor} />}
        <details className="cred-details">
          <summary>ورود با رمز عبور (اختیاری)</summary>
          <p className="hint">بدون رمز هم با کد پیامکی وارد می‌شود. اگر رمز بگذارید، با شماره موبایل یا نام کاربری و همین رمز هم می‌تواند وارد شود.</p>
          <Field label="نام کاربری (اختیاری)" error={fieldErrors.username}>
            <input dir="ltr" autoComplete="off" value={newUsername} maxLength={40} onChange={(e) => setNewUsername(e.target.value)} />
          </Field>
          <Field label="رمز عبور (حداقل ۱۰ کاراکتر)" error={fieldErrors.password}>
            <input type="password" dir="ltr" autoComplete="new-password" value={password} maxLength={200} onChange={(e) => setPassword(e.target.value)} />
          </Field>
        </details>
        <button className="primary" disabled={busy} aria-busy={busy}>{busy ? "در حال افزودن…" : "افزودن"}</button>
        <button type="button" disabled={busy} onClick={() => setAdding(false)}>انصراف</button>
      </form>
      </>}
    </SubPage>
  );
}
