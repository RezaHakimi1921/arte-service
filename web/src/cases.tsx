import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from "react";
import { api, ApiError } from "./api";
import { BillingSection, CreditSheet, MoneyBar, MultiCatalogSheet, TechServiceBilling, toman as tomanFmt, type Billing } from "./billing";
import { Badge, SectionHead, Skeleton, type Tone } from "./design";
import { useFeedback } from "./feedback";
import { MANUAL_WAIT_REASONS, PARTS_OPTIONS, WAIT_REASONS, actorText, caseCode, eventText, requestTypeLabel, statusText, type Alert } from "./labels";
import { progressOf, useWorkflow } from "./workflow";
import { PlateView } from "./plate";
import { BottomSheet, SelectSheet, SheetOption } from "./sheet";
import { PhotoSection, type CasePhoto } from "./photos";
import { mediaAddonLocked, type LicenseStatus } from "./license";
import { CustomerDamageSection, ReturnBanner } from "./damage";
import { CaseChecklistBlock, CaseFindingsBlock, type CaseChecklistRow, type CaseFinding } from "./workshop";
import { SurveySection, type CaseSurvey } from "./survey";
import { ROLE_NAMES } from "./labels";
import { Field, NumberInput, formatJalaliDate, formatNumber, toLatinDigits } from "./ui";
import { IntakeLaunchButtons } from "./quickIntake";
import type { IntakeMode } from "./serviceCatalog";
import { ServicePicker } from "./services";
import { FUEL_LEVELS, problemsFor } from "./vehicles";
import {
  IconCamera, IconCheck, IconClipboard, IconClock, IconGear, IconGrid, IconPencil, IconPlus,
  IconReceipt, IconUser, IconWrench,
} from "./caseIcons";
import { smsSendState } from "./smsQueue";

/* ───────── types ───────── */

type StageRef = { id: string; key: string; name: string; category: string; color: string; isTerminal: boolean };
export type CaseCardData = {
  id: string; number: number; customerName: string | null; customerMobile: string; assetTitle: string | null;
  assetIdentifier: string | null; stage: StageRef; assigneeName: string | null; stageEnteredAt: string;
  promisedAt: string | null; request: string; requestedServices: string[]; waitReason: string | null; alert?: Alert | null;
  reasons?: Alert[]; balanceRials?: number; openedAt?: string; reportedProblems?: string[];
  requestTypes?: string[];
  totalRials?: number; paidRials?: number; isCredit?: boolean; creditDueAt?: string | null;
  pendingReceipts?: number;
  hasNewService?: boolean;
  newServiceCount?: number;
  odometerKm?: number | null; fuelLevel?: number | null; assetKind?: string | null;
  flow?: string | null;
  lastEvent?: { type: string; occurredAt: string; data: Record<string, unknown> | null } | null;
};
type TransitionView = { id: string; label: string; isPrimary: boolean; requiresReason: boolean; toStage: { name: string; category: string; color: string } };
type TimelineEntry = { id: number; type: string; occurredAt: string; actor: string | null; data: Record<string, unknown> | null };
type CaseDetailView = {
  id: string; number: number; flow?: string; request: string; requestedServices: string[]; reportedProblems: string[]; requestTypes?: string[];
  fuelLevel: number | null;
  bodyStatus: string | null; bodyNotes: string | null; diagnosis: string | null; odometerKm: number | null;
  estimatedAmountRials: number | null; promisedAt: string | null; custodyStatus: string; intake: Record<string, string> | null;
  relation: string | null; waitReason: string | null; openedAt: string; stageEnteredAt: string; closedAt: string | null;
  stage: StageRef; customer: { id: string; fullName: string | null; mobile: string };
  asset: { id: string; title: string; identifier: string | null; kind: string; attributes: Record<string, string> | null } | null;
  assignee: { id: string; name: string } | null; parentCase: { id: string; number: number } | null;
  photos: CasePhoto[]; trackingCode: string | null; photosVisibleByDefault: boolean; isSample?: boolean;
  transitions: TransitionView[]; motorType?: string | null; checklist?: CaseChecklistRow[]; findings?: CaseFinding[]; canEdit: boolean; canManage: boolean; canAssign: boolean; timeline: TimelineEntry[];
  canSeeTimeline?: boolean;
  billing: Billing; warrantyUntil: string | null; creditDueAt: string | null; moneyHidden?: boolean;
  pendingReceipts?: number;
  returnMarkedAt?: string | null; returnReason?: string | null;
  survey: CaseSurvey | null; canFollowUp: boolean;
  services?: CaseServiceView[];
  /** Equal mean of non-cancelled service progress (ARTE-22); 0 when none. */
  servicesProgressPercent?: number;
  /** Display-only summary from service statuses — not Case.Stage. */
  servicesSummary?: { key: string; labelFa: string } | null;
  serviceAccess?: { canManageServices: boolean; isCoordinator: boolean; limitedDetail?: boolean };
};
type CaseServiceAccessFlags = {
  membershipId?: string;
  summaryOnly?: boolean;
  canManage: boolean; canWork: boolean; canAssign: boolean; canSeePrice: boolean; moneyHidden?: boolean;
  canEditPrice?: boolean; canRecordPerformer?: boolean; canRecordSelf?: boolean;
  canSeeAllWages?: boolean; canSeeOwnExpectedWage?: boolean;
};
type CaseServiceView = {
  id: string; title: string; description?: string | null; status: string; progressPercent: number;
  sortOrder?: number; version?: number; summaryOnly?: boolean;
  agreedPriceRials?: number | null;
  activeAssignees?: { membershipId: string; name: string }[];
  activePerformers?: { membershipId: string; name: string; workNote?: string | null; expectedWageRials?: number | null }[];
  access: CaseServiceAccessFlags;
};
type CaseServiceDetail = CaseServiceView & {
  checklistEnabled?: boolean;
  checklist?: unknown;
  saleRials?: number | null;
  linkedItemCount?: number;
  /** Parts and labor used in this service (doc 45 §7); amounts null when the viewer may not see prices. */
  items?: { id: string; kind: string; title: string; quantity: number; status: string; supplier: string; unitPriceRials: number | null; lineTotalRials: number | null }[];
  events?: { id: number; type: string; occurredAt: string; data?: unknown }[];
  assignments?: { id: string; membershipId: string; name: string; assignedAt: string; unassignedAt?: string | null; isActive: boolean }[];
  performers?: {
    id: string; membershipId: string; name: string; workNote?: string | null;
    recordedAt: string; voidedAt?: string | null; voidReason?: string | null; isActive: boolean;
    expectedWageRials?: number | null; wageGranted?: boolean;
  }[];
};

const CASE_SERVICE_STATUS: Record<string, string> = {
  registered: "ثبت‌شده", ready: "آماده کار", in_progress: "در حال انجام", awaiting_review: "منتظر بررسی",
  approved: "تأیید شده", waiting_part: "منتظر قطعه", waiting_customer: "منتظر مشتری", paused: "متوقف",
  returned_for_fix: "برگشت برای اصلاح", cancelled: "لغو شده",
};
const SERVICE_TONE: Record<string, Tone> = {
  registered: "neutral", ready: "info", in_progress: "info", awaiting_review: "warn", approved: "good",
  waiting_part: "warn", waiting_customer: "warn", paused: "warn", returned_for_fix: "danger", cancelled: "neutral",
};

const CASE_SERVICE_EVENT: Record<string, string> = {
  "case_service.created": "ثبت خدمت",
  "case_service.updated": "ویرایش خدمت",
  "case_service.status_changed": "تغییر وضعیت",
  "case_service.assigned": "تخصیص",
  "case_service.unassigned": "لغو تخصیص",
  "case_service.performer_recorded": "ثبت مجری واقعی",
  "case_service.performer_voided": "ابطال مجری",
  "case_service.cancelled": "لغو خدمت",
  "case_service.wage_granted": "ثبت استحقاق دستمزد",
};
type Assignable = { id: string; name: string; role: string };
export type CaseFilter = { category?: string; mine?: boolean; all?: boolean };

/* ───────── formatting (Jalali calendar everywhere) ───────── */

const faDateTime = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { month: "long", day: "numeric", hour: "2-digit", minute: "2-digit" });
const faWeekdayTime = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { weekday: "long", day: "numeric", month: "long", hour: "2-digit", minute: "2-digit" });
const faShort = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long", hour: "2-digit", minute: "2-digit" });

export function ago(iso: string) {
  const minutes = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  if (minutes < 60) return `${formatNumber(minutes)} دقیقه`;
  const hours = Math.round(minutes / 60);
  if (hours < 24) return `${formatNumber(hours)} ساعت`;
  return `${formatNumber(Math.round(hours / 24))} روز`;
}

const toman = (rials: number) => `${formatNumber(Math.round(rials / 10))} تومان`;

/** "امروز ساعت ۱۸:۰۰", "فردا …", otherwise a Jalali date. */
export function promiseText(iso: string) {
  const d = new Date(iso);
  const day = (x: Date) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
  const diff = Math.round((day(d) - day(new Date())) / 86400000);
  const time = new Intl.DateTimeFormat("fa-IR", { hour: "2-digit", minute: "2-digit" }).format(d);
  if (diff === 0) return `امروز ساعت ${time}`;
  if (diff === 1) return `فردا ساعت ${time}`;
  if (diff === -1) return `دیروز ساعت ${time}`;
  return faDateTime.format(d);
}

function StageChip({ stage }: { stage: { name: string; color: string } }) {
  return <span className={`chip stage-${stage.color}`}>{stage.name}</span>;
}

/* ───────── card ───────── */

/** "۲ ساعت مانده" / "۳ ساعت گذشته" until the promised delivery. */
function slaText(promisedAt: string): { text: string; late: boolean } {
  const ms = new Date(promisedAt).getTime() - Date.now();
  const late = ms < 0;
  const minutes = Math.round(Math.abs(ms) / 60000);
  const span = minutes < 60 ? `${formatNumber(minutes)} دقیقه` : minutes < 1440 ? `${formatNumber(Math.round(minutes / 60))} ساعت` : `${formatNumber(Math.round(minutes / 1440))} روز`;
  return { text: late ? `${span} از قول تحویل گذشته` : `${span} تا قول تحویل`, late };
}

function Progress({ stage }: { stage: StageRef }) {
  const wf = useWorkflow();
  if (!wf || stage.category === "cancelled") return null;
  const { path, index } = progressOf(wf.stages, stage);
  if (path.length < 2 || index < 0) return null;
  return (
    <span className="progress" role="img" aria-label={`مرحله ${formatNumber(index + 1)} از ${formatNumber(path.length)}: ${stage.name}`}>
      <span className="progress-track">
        {path.map((p, i) => (
          <span key={p.id} className={`progress-step${i < index ? " done" : i === index ? ` now stage-bg-${stage.category === "waiting" ? "orange" : stage.color}` : ""}`} />
        ))}
      </span>
      <span className="progress-caption muted small">مرحله {formatNumber(index + 1)} از {formatNumber(path.length)}</span>
    </span>
  );
}

/**
 * One look: what is this, where is it now, whose is it, what is owed, what happened last. The same structure on every
 * card, so cards in a row are the same size; the full page lives behind the card. `compact` (home lists) is the head only.
 */
export function CaseCard({ c, onOpen, compact = false }: { c: CaseCardData; onOpen: (id: string) => void; compact?: boolean }) {
  const wf = useWorkflow();
  // The status line already says "منتظر تصمیم استاد"; do not repeat it as a warning.
  const alerts = (c.reasons ?? (c.alert ? [c.alert] : [])).filter((a) => a.code !== "owner_decision" && !a.code.startsWith("due") && a.code !== "overdue");
  const status = statusText(c.stage, c.waitReason, null);
  const color = c.waitReason ? "orange" : c.stage.color;
  const sla = c.promisedAt && !c.stage.isTerminal ? slaText(c.promisedAt) : null;
  const total = c.totalRials ?? 0;
  const balance = c.balanceRials ?? 0;
  const prog = wf && c.stage.category !== "cancelled" ? progressOf(wf.stages, c.stage) : null;
  const ready = c.stage.category === "done" && !c.stage.isTerminal;
  const types = (c.requestTypes ?? []).map(requestTypeLabel);
  const problem = c.reportedProblems?.[0] ?? c.requestedServices?.[0] ?? (c.request ? c.request : null);
  const foot: { text: string; tone: "success" | "warn" | "danger" } | null =
    ready ? { text: "آماده تماس با مشتری", tone: "success" }
    : sla ? { text: sla.text, tone: sla.late ? "danger" : "warn" }
    : c.isCredit && c.creditDueAt ? { text: `موعد نسیه: ${faShort.format(new Date(c.creditDueAt))}`, tone: "warn" }
    : alerts[0] ? { text: alerts[0].text, tone: alerts[0].severity === "danger" ? "danger" : "warn" }
    : null;
  const open = () => onOpen(c.id);
  return (
    <article className={`case-card cc${compact ? " compact" : ""}`} role="button" tabIndex={0} onClick={open}
      onKeyDown={(e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); open(); } }}>
      <div className="cc-head">
        <div className="cc-main">
          <div className="cc-meta">
            <span className="case-code" dir="ltr">{caseCode(c.number)}</span>
            <span className={`status-pill stage-${color}`}>{status}</span>
            {c.flow === "quick" && <span className="status-pill">سریع</span>}
            {c.isCredit && <span className="status-pill credit">نسیه</span>}
            {(c.pendingReceipts ?? 0) > 0 && <span className="status-pill receipt-pending">رسید مشتری</span>}
            {c.hasNewService && (
              <span className="status-pill stage-new">
                {(c.newServiceCount ?? 1) > 1
                  ? `${formatNumber(c.newServiceCount!)} خدمت جدید`
                  : "خدمت جدید"}
              </span>
            )}
          </div>
          <h3>{c.assetTitle ?? "بدون وسیله"}</h3>
          {c.openedAt && (
            <p className="muted small">پذیرش: <span className="font-num">{formatJalaliDate(c.openedAt)}</span></p>
          )}
          {types.length > 0 && !compact && (
            <p className="muted small">{types.join(" · ")}</p>
          )}
          {c.assetIdentifier && !compact && <PlateView identifier={c.assetIdentifier} />}
          <p>
            {c.customerName ?? "بدون نام"}
            <span className="cc-dot" aria-hidden="true"> · </span>
            <span className="font-num" dir="ltr">{c.customerMobile}</span>
          </p>
        </div>
        <span className="cc-go" aria-hidden="true"><svg viewBox="0 0 24 24"><path d="m15 18-6-6 6-6" /></svg></span>
      </div>

      {!compact && (
        <>
          <div className="cc-stage">
            <div className="cc-stage-label">
              <span>{prog && prog.index >= 0 ? `مرحله ${formatNumber(prog.index + 1)} از ${formatNumber(prog.path.length)}` : "مرحله"}</span>
              <strong>{c.stage.name}</strong>
            </div>
            {prog && prog.index >= 0 && (
              <div className="cc-track" style={{ gridTemplateColumns: `repeat(${prog.path.length}, 1fr)` }} aria-hidden="true">
                {prog.path.map((st, k) => <span key={st.id} className={k <= prog.index ? "filled" : ""} />)}
              </div>
            )}
          </div>

          <div className="cc-details">
            <div><span>تعمیرکار</span><strong>{c.assigneeName ?? "بدون مسئول"}</strong></div>
            <div><span>تاریخ پذیرش</span><strong className="font-num">{c.openedAt ? formatJalaliDate(c.openedAt) : "—"}</strong></div>
            <div><span>شرح ایراد</span><strong>{problem ?? "—"}</strong></div>
          </div>

          <div className="cc-facts">
            <span>
              کارکرد <strong className="font-num">{c.odometerKm != null ? formatNumber(c.odometerKm) : "—"}</strong>
              {c.fuelLevel != null && <FuelMini level={c.fuelLevel} />}
            </span>
            <span>
              جمع <strong className="font-num">{total > 0 ? toman(total) : "—"}</strong>
            </span>
            <span className={balance > 0 && total > 0 ? "owe" : ""}>
              {total === 0 ? "بدون ردیف" : balance > 0 ? <>مانده <strong className="font-num">{toman(balance)}</strong></> : balance === 0 ? "تسویه" : "بستانکار"}
            </span>
          </div>

          <div className="cc-foot">
            <p>{c.lastEvent ? eventText(c.lastEvent.type, c.lastEvent.data) : "—"}</p>
            {foot && <span className={foot.tone}>{foot.tone === "success" ? "✓" : "⚠"} {foot.text}</span>}
          </div>
        </>
      )}
    </article>
  );
}

/** Fuel at intake as a small five-step bar (red empty … green full). */
function FuelMini({ level }: { level: number }) {
  return (
    <span className="fuel-mini" role="img" aria-label={`سوخت: ${FUEL_LEVELS[level] ?? ""}`}>
      {[0, 1, 2, 3, 4].map((i) => <i key={i} className={i <= level ? `on f${level}` : ""} />)}
    </span>
  );
}

/* ───────── list ───────── */

const FILTERS: { label: string; filter: CaseFilter }[] = [
  { label: "باز", filter: {} },
  { label: "کار", filter: { category: "active" } },
  { label: "منتظر", filter: { category: "waiting" } },
  { label: "آماده", filter: { category: "done" } },
  { label: "کارهای من", filter: { mine: true } },
  { label: "همه", filter: { all: true } },
];

const sameFilter = (a: CaseFilter, b: CaseFilter) => a.category === b.category && !!a.mine === !!b.mine && !!a.all === !!b.all;

export function CasesView({ initialFilter, onOpen, intake, onStartIntake, canCreate, draft, onDraft }: {
  initialFilter: CaseFilter; onOpen: (id: string) => void;
  intake: { primary: IntakeMode; secondary?: IntakeMode };
  onStartIntake: (mode: IntakeMode) => void;
  canCreate: boolean;
  /** An unfinished intake exists (kept while moving around the app). */
  draft?: boolean; onDraft?: () => void;
}) {
  const [filter, setFilter] = useState<CaseFilter>(initialFilter);
  const [q, setQ] = useState("");
  const [rows, setRows] = useState<CaseCardData[] | null>(null);

  useEffect(() => {
    const params = new URLSearchParams();
    if (filter.category) params.set("category", filter.category);
    if (filter.mine) params.set("mine", "true");
    if (filter.all) params.set("all", "true");
    if (q.trim()) params.set("q", toLatinDigits(q.trim()));
    const t = setTimeout(() => api<CaseCardData[]>(`/api/v1/cases?${params}`).then(setRows).catch(() => setRows([])), 200);
    return () => clearTimeout(t);
  }, [filter, q]);

  const filtered = q.trim() || !sameFilter(filter, {});

  return (
    <section className="cases2">
      <div className="page-intro cases-intro">
        <div>
          <span>مدیریت تعمیرات</span>
          <h1>پرونده‌ها</h1>
          <p>{rows ? `${formatNumber(rows.length)} پرونده${filtered ? " با این شرایط" : " فعال در تعمیرگاه"}` : "در حال بارگذاری…"}</p>
        </div>
        {canCreate && (
          <IntakeLaunchButtons intake={intake} draft={draft} onStart={onStartIntake} />
        )}
      </div>
      {draft && onDraft && (
        <button type="button" className="draft-banner" onClick={onDraft}>
          <strong>یک پذیرش نیمه‌کاره دارید</strong>
          <span>اطلاعاتی که وارد کرده‌اید نگه داشته شده؛ برای ادامه بزنید.</span>
        </button>
      )}
      <div className="case-tools">
        <label className="search-box">
          <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="7" /><path d="m20 20-4-4" /></svg>
          <input type="search" placeholder="جست‌وجوی نام، موبایل، پلاک یا کد پرونده" value={q} onChange={(e) => setQ(e.target.value)} aria-label="جستجوی پرونده" />
          {q && <button type="button" onClick={() => setQ("")}>پاک کردن</button>}
        </label>
        <div className="filters" role="tablist">
          {FILTERS.map((f) => (
            <button key={f.label} role="tab" type="button" aria-selected={sameFilter(f.filter, filter)}
              className={sameFilter(f.filter, filter) ? "active" : ""} onClick={() => setFilter(f.filter)}>
              {f.label}
            </button>
          ))}
        </div>
      </div>
      {rows && rows.length === 0 ? (
        filtered ? (
          <div className="empty-state">
            <h3>پرونده‌ای پیدا نشد</h3>
            <p className="muted">عبارت جست‌وجو یا فیلتر انتخاب‌شده را تغییر دهید.</p>
            <button type="button" className="link" onClick={() => { setQ(""); setFilter({}); }}>نمایش همه‌ی پرونده‌های باز</button>
          </div>
        ) : <EmptyCases canCreate={canCreate} />
      ) : (
        <>
          {rows && <div className="list-heading"><span>مرتب‌سازی: جدیدترین پذیرش</span><strong>{formatNumber(rows.length)} پرونده</strong></div>}
          <ul className="case-list">
            {rows?.map((c) => <li key={c.id}><CaseCard c={c} onOpen={onOpen} /></li>)}
          </ul>
        </>
      )}
    </section>
  );
}

export function EmptyCases({ canCreate }: { canCreate: boolean }) {
  return (
    <div className="empty-state">
      <h3>پرونده بازی ندارید</h3>
      <p className="muted">
        {canCreate
          ? "با دکمه «پذیرش» وسیله تازه را ثبت کنید. پرونده‌های تحویل‌شده در فیلتر «همه» هستند."
          : "وقتی کاری به شما سپرده شود، این‌جا می‌بینید و مرحله به مرحله جلو می‌برید."}
      </p>
    </div>
  );
}

/* ───────── detail ───────── */

type Sheet = null | "actions" | "assign" | "note" | "wait" | "parts" | "promise" | "credit" | "link";

export function CaseDetail({ id, onBack, onDeleted, focusSurvey = false, offeredServiceKeys, license, onBuyAddon }: {
  id: string; onBack: () => void; onDeleted: (number: number) => void; focusSurvey?: boolean;
  offeredServiceKeys?: string[] | null; license?: LicenseStatus | null; onBuyAddon?: () => void;
}) {
  const { notify } = useFeedback();
  const [c, setC] = useState<CaseDetailView | null>(null);
  const [notFound, setNotFound] = useState(false);
  const [sheet, setSheet] = useState<Sheet>(null);
  const [pending, setPending] = useState<TransitionView | null>(null);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [converting, setConverting] = useState(false);
  const [editing, setEditing] = useState(false);
  const [diagnosingEdit, setDiagnosingEdit] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [note, setNote] = useState("");
  const [staff, setStaff] = useState<Assignable[]>([]);
  const [balanceDue, setBalanceDue] = useState(0);
  const [paySignal, setPaySignal] = useState(0);
  /** Make/CaseDetail: نمای کلی · صورتحساب · تاریخچه (تصمیم مالک: عین Make، با تب). */
  const [tab, setTab] = useState<"overview" | "invoice" | "timeline">("overview");
  const [busySmsResend, setBusySmsResend] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      setC(await api<CaseDetailView>(`/api/v1/cases/${id}`));
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) setNotFound(true);
    }
  }, [id]);
  useEffect(() => { load(); }, [load]);
  useEffect(() => {
    if (focusSurvey) setTab("overview");
  }, [focusSurvey]);
  useEffect(() => {
    if (c && c.canSeeTimeline === false && tab === "timeline") setTab("overview");
  }, [c, tab]);
  useEffect(() => {
    if (c?.canAssign && staff.length === 0) api<Assignable[]>("/api/v1/staff/assignable").then(setStaff).catch(() => {});
  }, [c?.canAssign, staff.length]);

  const close = useCallback(() => { setSheet(null); setPending(null); }, []);

  async function act<T>(work: () => Promise<T>, ok: string, after?: (r: T) => void) {
    if (busy) return;
    setBusy(true);
    try {
      const r = await work();
      after?.(r);
      notify(ok);
      close();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "خطا", "error");
      if (err instanceof ApiError && err.status === 409) await load();
    } finally {
      setBusy(false);
    }
  }

  async function convertToFull() {
    if (busy || converting) return;
    setConverting(true);
    try {
      await api(`/api/v1/cases/${id}/convert-to-full`, { method: "POST" });
      notify("به پذیرش کامل تبدیل شد");
      await load();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "تبدیل انجام نشد", "error");
    } finally {
      setConverting(false);
    }
  }

  async function resendQueuedSms(messageKey: string) {
    if (busySmsResend || !c) return;
    setBusySmsResend(messageKey);
    try {
      const res = await api<{ accepted: boolean; error?: string | null }>("/api/v1/sms/queue/resend", {
        body: { caseId: c.id, messageKey },
      });
      await load();
      if (res.accepted) notify("پیامک دوباره ارسال شد");
      else notify(res.error === "queued_no_credit" ? "اعتبار کافی نیست؛ در صف ماند" : "ارسال انجام نشد", "error");
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "ارسال مجدد انجام نشد", "error");
    } finally {
      setBusySmsResend(null);
    }
  }

  async function run(t: TransitionView, extra: { reason?: string; waitReason?: string; allowCredit?: boolean; creditDueAt?: string | null } = {}) {
    if (t.requiresReason && !extra.reason) {
      setPending(t);
      setReason("");
      setSheet("actions");
      return;
    }
    if (busy) return;
    setBusy(true);
    try {
      const updated = await api<CaseDetailView & { smsNotice?: string | null }>(`/api/v1/cases/${id}/transitions/${t.id}`, { body: extra });
      setC(updated);
      notify(updated.smsNotice || `انجام شد: ${t.label}`, updated.smsNotice ? "error" : undefined);
      close();
    } catch (err) {
      if (err instanceof ApiError && err.body?.code === "balance_due") {
        setPending(t);
        setBalanceDue(Number(err.body.balanceRials ?? 0));
        setSheet("credit");
      } else if (err instanceof ApiError && err.body?.code === "wait_reason_required") {
        setPending(t);
        setSheet("parts");
      } else {
        notify(err instanceof ApiError ? err.message : "خطا", "error");
        if (err instanceof ApiError && err.status === 409) await load();
      }
    } finally {
      setBusy(false);
    }
  }

  if (notFound) return <section><button className="link back" onClick={onBack}>→ پرونده‌ها</button><p className="empty muted">پرونده پیدا نشد.</p></section>;
  if (!c) return <Skeleton variant="case" label="در حال بارگذاری پرونده" />;

  const smsLog = c.timeline.filter((e) => e.type === "customer.sms");
  const staffSmsLog = c.timeline.filter((e) => e.type === "staff.sms");
  const photos = c.photos ?? [];
  const checklist = c.checklist ?? [];
  const findings = c.findings ?? [];
  const primary = c.transitions.find((t) => t.isPrimary);
  const others = c.transitions.filter((t) => t !== primary);

  const canSeeMoney = c.billing.canRecordPayments;
  const openInvoice = () => setTab("invoice");

  const hasRequest = !!(c.request || c.reportedProblems.length || c.requestedServices.length);
  const hasDiagnosis = !!(c.diagnosis && c.diagnosis.trim());
  const checklistChecked = checklist.filter((r) => r.isChecked).length;
  const checklistDone = checklist.length === 0 || checklist.every((r) => !r.isRequired || r.isChecked);
  const diagnosisBadge = hasDiagnosis
    ? "ثبت شده"
    : checklist.length > 0
      ? `${formatNumber(checklistChecked)}/${formatNumber(checklist.length)} چک‌لیست`
      : "در انتظار ثبت";
  const diagnosisBadgeTone: "good" | "warn" | "subtle" = hasDiagnosis || (checklist.length > 0 && checklistDone)
    ? "good"
    : checklist.length > 0
      ? "subtle"
      : "warn";
  const stageKey = c.stage.key;
  const isDelivered = stageKey === "delivered" || stageKey === "closed" || c.stage.category === "closed";
  const isReady = stageKey === "ready" || c.stage.category === "ready";
  const diagnosing = stageKey === "diagnosing" || stageKey.includes("diagnos");
  const repairing = stageKey === "repairing" || stageKey.includes("repair");

  type StepState = "done" | "current" | "todo";
  const step1: StepState = hasRequest ? "done" : "current";
  const step2: StepState = hasDiagnosis && checklistDone ? "done" : diagnosing || step1 === "done" ? "current" : "todo";
  const step3: StepState = findings.length > 0 && (repairing || isReady || isDelivered) ? "done"
    : repairing || (step2 === "done" && !isDelivered) ? "current" : findings.length > 0 ? "done" : "todo";
  const step4: StepState = photos.length > 0 ? (isReady || isDelivered ? "done" : "current") : step3 !== "todo" ? "current" : "todo";

  const actionRail = c.transitions.length > 0 ? (
    <div className="case-action-rail compact" data-tour="next-action" aria-label="اقدام بعدی">
      {primary && (
        <button className="primary block" disabled={busy} aria-busy={busy} onClick={() => run(primary)}>
          {busy ? "در حال انجام…" : primary.label}
        </button>
      )}
      <button type="button" className="secondary block" onClick={() => setSheet("actions")}>اقدام‌های دیگر</button>
    </div>
  ) : null;

  return (
    <section className="case-page">
      <button className="link back" onClick={onBack}>→ پرونده‌ها</button>

      {/* Hero: decision facts — Make/CaseDetail hierarchy, Arte tokens. */}
      <header className="card case-hero" data-tour="case-head">
        <div className="case-row-top">
          <span className="case-code" dir="ltr">{caseCode(c.number)}</span>
          <span className="case-row-pills">
            {c.flow === "quick" && <span className="status-pill">سریع</span>}
            <StageChip stage={c.stage} />
          </span>
        </div>
        <p className={`status-line stage-${c.waitReason ? "orange" : c.stage.color}`}>
          {statusText(c.stage, c.waitReason, c.assignee?.name)} · {ago(c.stageEnteredAt)}
        </p>
        {c.asset && (
          <div className="case-hero-vehicle">
            <strong className="asset-title">{c.asset.title}</strong>
            {c.asset.identifier ? <PlateView identifier={c.asset.identifier} /> : <span className="badge warn">بدون پلاک</span>}
          </div>
        )}
        <div className="case-hero-customer">
          <div className="case-hero-customer-text">
            <span className="muted small">مشتری</span>
            <strong>{c.customer.fullName ?? "بدون نام"}</strong>
            <span className="font-num muted small" dir="ltr">{c.customer.mobile}</span>
          </div>
          <a className="call-button" href={`tel:${c.customer.mobile}`} aria-label={`تماس با ${c.customer.mobile}`}>
            <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path d="M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1 1 .4 1.9.7 2.8a2 2 0 0 1-.5 2.1L8 9.9a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.8.7a2 2 0 0 1 1.7 2z" /></svg>
            تماس
          </a>
        </div>
        {(c.requestTypes?.length ?? 0) > 0 && (
          <div className="chips tight">
            {c.requestTypes!.map((k) => (
              <span key={k} className="chip-button active static">{requestTypeLabel(k)}</span>
            ))}
          </div>
        )}
        {c.flow !== "quick" && <Progress stage={c.stage} />}
        {(c.services?.length ?? 0) > 0 && (
          <p className="muted small case-services-summary" aria-label="خلاصه وضعیت خدمات">
            {c.servicesSummary?.labelFa ?? "خدمات"}
            {" · "}
            <span className="font-num">{formatNumber(Math.round(c.servicesProgressPercent ?? 0))}٪</span>
          </p>
        )}
        <div className="head-facts">
          <button type="button" className="fact" onClick={() => c.canAssign && setSheet("assign")} disabled={!c.canAssign}>
            <span className="muted small">مسئول</span>
            <span>{c.assignee?.name ?? "تعیین نشده"}</span>
          </button>
          <button type="button" className="fact" onClick={() => c.canManage && setSheet("promise")} disabled={!c.canManage}>
            <span className="muted small">قول تحویل</span>
            <span>{c.promisedAt ? promiseText(c.promisedAt) : "تعیین نشده"}</span>
          </button>
        </div>
        {c.warrantyUntil && (
          <p className="muted small">
            ضمانت تا {new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long", year: "numeric" }).format(new Date(c.warrantyUntil))}
          </p>
        )}
        {c.parentCase && <p className="muted small">برگشتی پرونده <span dir="ltr">{caseCode(c.parentCase.number)}</span></p>}
        {canSeeMoney && (
          <MoneyBar money={c.billing.money} onDetails={openInvoice} embedded />
        )}
      </header>

      {(c.stage.key === "delivered" || c.returnMarkedAt) && (
        <ReturnBanner
          caseId={c.id}
          canManage={c.canManage}
          stageKey={c.stage.key}
          stageName={c.stage.name}
          returnMarkedAt={c.returnMarkedAt}
          returnReason={c.returnReason}
          onDone={load}
        />
      )}

      {canSeeMoney && c.stage.key === "delivered" && c.billing.money.balanceRials > 0 && (
        <div className="credit-bar" role="status">
          <span>
            <strong>نسیه</strong> · مانده <span className="font-num">{tomanFmt(c.billing.money.balanceRials)}</span>
            {c.creditDueAt && <> · موعد {new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long" }).format(new Date(c.creditDueAt))}</>}
          </span>
          <button type="button" className="primary" onClick={() => { openInvoice(); setPaySignal((n) => n + 1); }}>ثبت پرداخت</button>
        </div>
      )}
      {canSeeMoney && c.creditDueAt && c.stage.key !== "delivered" && (
        <p className="muted small">
          موعد پرداخت نسیه: {new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long" }).format(new Date(c.creditDueAt))}
        </p>
      )}

      {(() => {
        const missing = (c.checklist ?? []).filter((r) => r.isRequired && !r.isChecked);
        if (missing.length === 0 || c.stage.isTerminal || c.stage.category === "active") return null;
        return (
          <div className="notice warn" role="status">
            چک‌لیست اجباری ناقص است ({formatNumber(missing.length)} مورد). قبل از شروع کار، موارد لازم را تیک بزنید.
          </div>
        );
      })()}

      <div className="case-tabs case-tabs-seg" role="tablist" aria-label="بخش‌های پرونده">
        {([
          ["overview", "نمای کلی", IconGrid, false] as const,
          ...(c.moneyHidden ? [] : [["invoice", "صورتحساب", IconReceipt, (c.pendingReceipts ?? 0) > 0] as const]),
          ...(c.canSeeTimeline !== false ? [["timeline", "تاریخچه", IconClock, false] as const] : []),
        ]).map(([key, label, Icon, alert]) => (
          <button
            key={key}
            type="button"
            role="tab"
            id={`case-tab-${key}`}
            aria-selected={tab === key}
            aria-controls={`case-panel-${key}`}
            className={`${tab === key ? "active" : ""}${alert ? " has-alert" : ""}`.trim() || undefined}
            onClick={() => setTab(key)}
          >
            <Icon size={16} />
            {label}
            {alert && <span className="tab-alert-dot" aria-label="رسید مشتری در انتظار" />}
          </button>
        ))}
      </div>

      {tab === "overview" && (
        <div className="case-tab-panel" role="tabpanel" id="case-panel-overview" aria-labelledby="case-tab-overview">
          {actionRail}
          {c.flow === "quick" && c.canManage && c.stage.key !== "delivered" && c.stage.key !== "cancelled" && (
            <>
              <p className="hint">اگر کار از روغن و لاستیک بزرگ‌تر شد، پرونده به گردش‌کار عادی و مرحلهٔ «پذیرش شد» می‌رود.</p>
              <button type="button" className="secondary block" disabled={busy || converting} aria-busy={converting}
                onClick={() => void convertToFull()}>
                {converting ? "در حال تبدیل…" : "تبدیل به پذیرش کامل"}
              </button>
            </>
          )}
          {c.survey && <SurveySection caseId={c.id} survey={c.survey} canFollowUp={c.canFollowUp} focus={focusSurvey} onChange={load} />}

          <ol className="case-process" aria-label="سلسله‌مراتب پرونده">
            <ProcessStep
              state={step1}
              icon={<IconUser size={18} />}
              kicker="شرح پذیرش"
              title="درخواست مشتری"
              defaultOpen={false}
              badge={hasRequest ? "ثبت شده" : "ناقص"}
              badgeTone={hasRequest ? "good" : "warn"}
              action={c.canEdit ? (
                <button type="button" className="link case-step-link" onClick={() => setEditing(true)}>
                  <IconPencil size={14} />ویرایش درخواست
                </button>
              ) : undefined}
            >
              {(c.requestTypes?.length ?? 0) > 0 && (
                <div className="tag-row">
                  {c.requestTypes!.map((k) => <span key={k} className="case-tag">{requestTypeLabel(k)}</span>)}
                </div>
              )}
              {c.reportedProblems.length > 0 && (
                <div className="tag-row">
                  {c.reportedProblems.map((p) => <span key={p} className="case-tag">{p}</span>)}
                </div>
              )}
              {c.request
                ? <p className="case-request-text">{c.request}</p>
                : <p className="muted small">شرح مشتری ثبت نشده.</p>}
              {c.requestedServices.length > 0 && (
                <Detail label="خدمات درخواستی" value={c.requestedServices.join("، ")} />
              )}
              {canSeeMoney && c.estimatedAmountRials != null && (
                <Detail label="برآورد هزینه" value={toman(c.estimatedAmountRials)} />
              )}
            </ProcessStep>

            <ProcessStep
              state={step2}
              icon={<IconWrench size={18} />}
              kicker="بررسی فنی"
              title="بررسی و عیب‌یابی"
              badge={diagnosisBadge}
              badgeTone={diagnosisBadgeTone}
              defaultOpen={false}
              action={c.canEdit ? (
                <button type="button" className="link case-step-link" onClick={() => setDiagnosingEdit(true)}>
                  <IconPencil size={14} />{hasDiagnosis ? "ویرایش عیب‌یابی" : "ثبت عیب‌یابی"}
                </button>
              ) : undefined}
            >
              {hasDiagnosis && <p className="case-request-text">{c.diagnosis}</p>}
              {!hasDiagnosis && checklist.length === 0 && (
                <div className="case-step-empty">
                  <IconClipboard size={28} />
                  <p>هنوز گزارش عیب‌یابی ثبت نشده.</p>
                  {c.canEdit && (
                    <button type="button" className="primary block case-step-cta" onClick={() => setDiagnosingEdit(true)}>
                      <IconPlus size={16} />ثبت نتیجه عیب‌یابی
                    </button>
                  )}
                </div>
              )}
              {!hasDiagnosis && checklist.length > 0 && (
                <p className="muted small">متن عیب‌یابی هنوز نوشته نشده؛ چک‌لیست زیر را کامل کنید یا نتیجه را ثبت کنید.</p>
              )}
              <CaseChecklistBlock
                caseId={c.id}
                checklist={checklist}
                motorType={c.motorType ?? null}
                canEdit={c.canEdit || c.canManage}
                onChange={load}
                framed
              />
            </ProcessStep>

            <ProcessStep
              state={step3}
              icon={<IconGear size={18} />}
              kicker="کار انجام‌شده"
              title="اقدامات و ایرادها"
              badge={`${formatNumber(findings.length)} اقدام`}
              badgeTone={findings.length > 0 ? "good" : "subtle"}
            >
              <CaseFindingsBlock
                caseId={c.id}
                findings={findings}
                canEdit={c.canEdit || c.canManage}
                onChange={load}
                framed
              />
            </ProcessStep>

            <ProcessStep
              state={step4}
              icon={<IconCamera size={18} />}
              kicker="مستندات"
              title="تصاویر پرونده"
              badge={`${formatNumber(photos.length)} تصویر`}
              badgeTone={photos.length > 0 ? "good" : "subtle"}
            >
              <PhotoSection
                caseId={c.id}
                photos={photos}
                stageKey={c.stage.key}
                canAdd={c.canEdit && c.stage.key !== "cancelled"}
                onChange={load}
                visibleByDefault={c.photosVisibleByDefault}
                mediaLocked={!!license && mediaAddonLocked(license)}
                onBuyAddon={onBuyAddon}
                bare
              />
            </ProcessStep>
          </ol>

          <CaseServicesBlock
            caseId={c.id}
            services={c.services ?? []}
            canAdd={!!(c.serviceAccess?.canManageServices || c.serviceAccess?.isCoordinator)}
            canSeeCost={!!c.billing?.canSeeCost}
            act={act}
            busy={busy}
            onReload={load}
          />

          <Collapsible title="پذیرش و وضعیت ظاهری">
            <Detail label="کیلومتر" value={c.odometerKm != null ? `${formatNumber(c.odometerKm)} کیلومتر` : "—"} />
            <Detail label="میزان سوخت" value={c.fuelLevel != null ? FUEL_LEVELS[c.fuelLevel] : "بررسی نشده"} />
            <Detail label="وضعیت بدنه" value={c.bodyStatus === "ok" ? "سالم" : c.bodyStatus === "damaged" ? `آسیب: ${c.bodyNotes ?? "—"}` : "بررسی نشده"} />
            {c.intake && <Detail label="همراه وسیله" value={Object.entries(c.intake).map(([k, v]) => (v === "دارد" ? k : `${k}: ${v}`)).join("، ")} />}
            <Detail label="محل وسیله" value={c.custodyStatus === "in_shop" ? "در تعمیرگاه" : "دست مشتری"} />
            {c.asset?.attributes && <VehicleAttributes attributes={c.asset.attributes} />}
            {c.canManage && (
              <button onClick={() => act(
                () => api<CaseDetailView>(`/api/v1/cases/${id}`, { method: "PATCH", body: { custodyStatus: c.custodyStatus === "in_shop" ? "with_customer" : "in_shop" } }),
                "ذخیره شد", setC)}>
                {c.custodyStatus === "in_shop" ? "وسیله دست مشتری است" : "وسیله در تعمیرگاه است"}
              </button>
            )}
          </Collapsible>

          {c.canManage && (
            <button type="button" className="block delete-case" onClick={() => setConfirmDelete(true)}>
              حذف پرونده
            </button>
          )}
        </div>
      )}

      {tab === "invoice" && !c.moneyHidden && (
        <div className="case-tab-panel" role="tabpanel" id="case-panel-invoice" aria-labelledby="case-tab-invoice">
          {c.billing.myServices ? (
            <TechServiceBilling services={c.billing.myServices} />
          ) : (
            <>
              {/* مانده فقط در هیرو است — اینجا تکرار نشود (arte-no-duplicate-ui). */}
              <BillingSection caseId={c.id} billing={c.billing} canAssignLabor={c.canAssign} paySignal={paySignal} vehicleKind={c.asset?.kind ?? null}
                caseAssigneeId={c.assignee?.id} canCompensate={c.canManage}
                services={(c.services ?? []).filter((s) => !s.summaryOnly && s.status !== "cancelled").map((s) => ({ id: s.id, title: s.title }))}
                onChange={(b) => { setC({ ...c, billing: b }); load(); }}
                onReceiptsChange={load} />
              <CustomerDamageSection caseId={c.id} canManage={c.canManage} caseAssigneeId={c.assignee?.id} onChanged={load}
                mediaLocked={!!license && mediaAddonLocked(license)} onBuyAddon={onBuyAddon} />
            </>
          )}
        </div>
      )}

      {tab === "timeline" && c.canSeeTimeline !== false && (
        <div className="case-tab-panel" role="tabpanel" id="case-panel-timeline" aria-labelledby="case-tab-timeline" data-tour="timeline">
          {(() => {
            const historyEvents = c.timeline.filter((e) => e.type !== "customer.sms" && e.type !== "staff.sms");
            return (
              <details className="card case-section case-history-fold">
                <summary className="case-section-head case-history-summary">
                  <span className="case-step-icon"><IconClock size={18} /></span>
                  <div>
                    <span className="case-money-kicker">رویدادها</span>
                    <h2 className="case-section-title">تاریخچه پرونده</h2>
                  </div>
                  <span className="case-step-badge subtle font-num">{formatNumber(historyEvents.length)} رویداد</span>
                </summary>
                {historyEvents.length === 0 ? (
                  <p className="muted">هنوز رویدادی ثبت نشده.</p>
                ) : (
                  <ol className="timeline">
                    {historyEvents.map((e) => (
                      <li key={e.id}>
                        <span className="timeline-text">{eventText(e.type, e.data)}</span>
                        <span className="muted small timeline-meta"><strong className="timeline-actor">{actorText(e.type, e.actor)}</strong> · {faDateTime.format(new Date(e.occurredAt))}</span>
                      </li>
                    ))}
                  </ol>
                )}
              </details>
            );
          })()}

          {/* staff.sms was written by NotifyMasters but only customer.sms appeared under «پیامک‌های مشتری». */}
          {staffSmsLog.length > 0 && (
            <section className="card inv-section sms-card">
              <header className="inv-section-head">
                <h2 className="inv-section-title">پیامک‌های کارکنان ({formatNumber(staffSmsLog.length)})</h2>
              </header>
              <ul className="sms-log">
                {staffSmsLog.map((e) => {
                  const kind = String(e.data?.kind ?? "");
                  const state = smsSendState(!!e.data?.sent, e.data?.error);
                  const showResend = c.canManage && e.data?.error === "queue_cancelled" && kind;
                  const who = typeof e.data?.toName === "string" && e.data.toName
                    ? String(e.data.toName)
                    : typeof e.data?.toLast4 === "string" && e.data.toLast4
                      ? `…${e.data.toLast4}`
                      : null;
                  return (
                    <li key={e.id} className={state.className}>
                      <div className="sms-log-copy">
                        <strong>{STAFF_SMS_KIND[String(e.data?.kind)] ?? "پیامک کارکنان"}</strong>
                        <span className="muted small">
                          {faDateTime.format(new Date(e.occurredAt))}
                          {who ? ` · به ${who}` : ""}
                        </span>
                      </div>
                      <span className="sms-log-state">
                        {state.label}
                        {showResend && (
                          <button
                            type="button"
                            className="link"
                            style={{ marginInlineStart: "var(--sp-2)" }}
                            disabled={busySmsResend === kind}
                            aria-busy={busySmsResend === kind}
                            onClick={() => void resendQueuedSms(kind)}
                          >
                            {busySmsResend === kind ? "در حال ارسال…" : "ارسال مجدد"}
                          </button>
                        )}
                      </span>
                    </li>
                  );
                })}
              </ul>
            </section>
          )}

          {smsLog.length > 0 && (
            <section className="card inv-section sms-card">
              <header className="inv-section-head">
                <h2 className="inv-section-title">پیامک‌های مشتری ({formatNumber(smsLog.length)})</h2>
              </header>
              <ul className="sms-log">
                {smsLog.map((e) => {
                  const kind = String(e.data?.kind ?? "");
                  const state = smsSendState(!!e.data?.sent, e.data?.error);
                  const showResend = c.canManage && e.data?.error === "queue_cancelled" && kind;
                  return (
                    <li key={e.id} className={state.className}>
                      <div className="sms-log-copy">
                        <strong>{SMS_KIND[kind] ?? "پیامک"}</strong>
                        <span className="muted small">{faDateTime.format(new Date(e.occurredAt))}</span>
                      </div>
                      <span className="sms-log-state">
                        {state.label}
                        {showResend && (
                          <button
                            type="button"
                            className="link"
                            style={{ marginInlineStart: "var(--sp-2)" }}
                            disabled={busySmsResend === kind}
                            aria-busy={busySmsResend === kind}
                            onClick={() => void resendQueuedSms(kind)}
                          >
                            {busySmsResend === kind ? "در حال ارسال…" : "ارسال مجدد"}
                          </button>
                        )}
                      </span>
                    </li>
                  );
                })}
              </ul>
            </section>
          )}
        </div>
      )}

      <BottomSheet open={editing} title="ویرایش درخواست مشتری" onClose={() => setEditing(false)}>
        {editing && <CaseEditForm c={c} offeredServiceKeys={offeredServiceKeys} onDone={(updated) => { setEditing(false); if (updated) { setC(updated); notify("ذخیره شد"); } }} />}
      </BottomSheet>

      <BottomSheet open={confirmDelete} title="حذف پرونده" onClose={() => !busy && setConfirmDelete(false)}>
        <p className="muted small">پرونده از لیست فعال‌ها برداشته می‌شود؛ در صورت نیاز از سطل زباله قابل بازگردانی است.</p>
        <SheetOption
          label={busy ? "در حال حذف…" : "بله، حذف شود"}
          tone="danger"
          disabled={busy}
          onClick={() => act(
            () => api(`/api/v1/cases/${id}`, { method: "DELETE" }),
            "پرونده حذف شد",
            () => { setConfirmDelete(false); onDeleted(c.number); },
          )}
        />
        <SheetOption label="انصراف" disabled={busy} onClick={() => setConfirmDelete(false)} />
      </BottomSheet>

      <BottomSheet open={diagnosingEdit} title={hasDiagnosis ? "ویرایش عیب‌یابی" : "ثبت عیب‌یابی"} onClose={() => setDiagnosingEdit(false)}>
        {diagnosingEdit && (
          <DiagnosisForm
            c={c}
            onDone={(updated) => {
              setDiagnosingEdit(false);
              if (updated) { setC(updated); notify("عیب‌یابی ذخیره شد"); }
            }}
          />
        )}
      </BottomSheet>

      {/* ── sheets ── */}
      <BottomSheet open={sheet === "actions"} title={pending ? `دلیل «${pending.label}»` : "مدیریت پرونده"} onClose={close}>
        {pending ? (
          <form onSubmit={(e) => { e.preventDefault(); if (reason.trim()) run(pending, { reason: reason.trim() }); }}>
            {pending.label.includes("ضمانت") && c.warrantyUntil && new Date(c.warrantyUntil).getTime() < Date.now() && (
              <p className="notice warn" role="status">مدت ضمانت این پرونده تمام شده؛ سرور بازگشایی در ضمانت را نمی‌پذیرد.</p>
            )}
            <Field label="دلیل">
              <input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} />
            </Field>
            <button className="primary block" disabled={busy || !reason.trim()} aria-busy={busy}>تأیید</button>
          </form>
        ) : (
          <>
            {others.map((t) => (
              <SheetOption key={t.id} label={t.label}
                hint={t.label.includes("ضمانت") && c.warrantyUntil && new Date(c.warrantyUntil).getTime() < Date.now()
                  ? "ضمانت تمام شده — قابل اجرا نیست"
                  : `مرحله بعد: ${t.toStage.name}`}
                disabled={busy || (t.label.includes("ضمانت") && !!c.warrantyUntil && new Date(c.warrantyUntil).getTime() < Date.now())}
                tone={t.toStage.category === "cancelled" ? "danger" : undefined} onClick={() => run(t)} />
            ))}
            {c.canEdit && !c.stage.isTerminal && (
              <SheetOption
                label={c.waitReason ? "رفع توقف" : "توقف موقت کار"}
                hint={c.waitReason ? "کار دوباره جریان بگیرد" : "ثبت دلیل و زمان پیگیری"}
                disabled={busy}
                onClick={() => setSheet("wait")}
              />
            )}
            {c.canAssign && (
              <SheetOption label="تغییر مسئول" hint="واگذاری به همکار دیگر" disabled={busy} onClick={() => setSheet("assign")} />
            )}
            <SheetOption label="افزودن یادداشت" hint="ثبت نکته در تاریخچه" disabled={busy} onClick={() => setSheet("note")} />
            {c.trackingCode && (
              <SheetOption label="لینک پیگیری مشتری" hint="باز کردن، پیامک یا اشتراک‌گذاری" disabled={busy} onClick={() => setSheet("link")} />
            )}
          </>
        )}
      </BottomSheet>

      <CreditSheet open={sheet === "credit"} balanceRials={balanceDue} busy={busy} onClose={close}
        onPay={() => { close(); setPaySignal((n) => n + 1); }}
        onCredit={(dueIso) => pending && run(pending, { allowCredit: true, creditDueAt: dueIso })} />

      {c.trackingCode && (
        <BottomSheet open={sheet === "link"} title="لینک پیگیری مشتری" onClose={close}>
          <p className="muted small">مشتری با این لینک، بدون ورود، وضعیت کار، قطعات و هزینه را می‌بیند.</p>
          {c.isSample && <p className="hint">پرونده‌ی نمونه است؛ صفحه باز می‌شود ولی پیامک به مشتری فرستاده نمی‌شود.</p>}
          <SheetOption label="باز کردن صفحه‌ی مشتری" hint="همان چیزی که مشتری می‌بیند"
            onClick={() => { window.open(`/t/${c.trackingCode}`, "_blank", "noopener"); close(); }} />
          {!c.isSample && (
            <SheetOption label={busy ? "در حال ارسال…" : "ارسال دوباره با پیامک"} hint="به شماره‌ی مشتری · هزینه‌ی یک پیامک از اعتبار کم می‌شود" disabled={busy}
              onClick={() => act(() => api(`/api/v1/cases/${id}/send-link`, { method: "POST" }), "لینک برای مشتری پیامک شد", () => { close(); load(); })} />
          )}
          {"share" in navigator && (
            <SheetOption label="اشتراک‌گذاری" hint="واتساپ، تلگرام، پیامک گوشی…"
              onClick={() => { navigator.share({ title: "پیگیری کار شما", url: `${location.origin}/t/${c.trackingCode}` }).catch(() => {}); close(); }} />
          )}
          <SheetOption label="کپی لینک"
            onClick={() => { navigator.clipboard?.writeText(`${location.origin}/t/${c.trackingCode}`).then(() => notify("لینک کپی شد"), () => {}); close(); }} />
        </BottomSheet>
      )}

      <BottomSheet open={sheet === "parts"} title="قطعه را چه کسی تهیه می‌کند؟" onClose={close}>
        {PARTS_OPTIONS.map((o) => (
          <SheetOption key={o.value} label={o.label} hint={o.hint} disabled={busy} onClick={() => pending && run(pending, { waitReason: o.value })} />
        ))}
      </BottomSheet>

      <SelectSheet open={sheet === "assign"} title="مسئول پرونده" onClose={close} busy={busy} value={c.assignee?.id}
        items={staff.map((s) => ({ value: s.id, label: s.name, group: ROLE_NAMES[s.role] ?? s.role }))} noneLabel="برداشتن مسئول"
        onSelect={(v) => act(() => api<CaseDetailView>(`/api/v1/cases/${id}/assign`, { body: { assigneeId: v } }),
          v ? `سپرده شد به ${staff.find((s) => s.id === v)?.name ?? ""}` : "مسئول برداشته شد", setC)} />

      <BottomSheet open={sheet === "wait"} title={c.waitReason ? "کار دوباره جریان دارد؟" : "چرا کار متوقف است؟"} onClose={close}>
        {c.waitReason ? (
          <SheetOption label="بله، توقف برطرف شد" tone="primary" disabled={busy}
            onClick={() => act(() => api<CaseDetailView>(`/api/v1/cases/${id}/wait`, { body: { waitReason: null } }), "کار دوباره جریان گرفت", setC)} />
        ) : (
          MANUAL_WAIT_REASONS.map((r) => (
            <SheetOption key={r} label={WAIT_REASONS[r]} disabled={busy}
              onClick={() => act(() => api<CaseDetailView>(`/api/v1/cases/${id}/wait`, { body: { waitReason: r } }), "ثبت شد", setC)} />
          ))
        )}
      </BottomSheet>

      <BottomSheet open={sheet === "note"} title="یادداشت" onClose={close}>
        <form onSubmit={(e) => {
          e.preventDefault();
          if (note.trim()) act(() => api(`/api/v1/cases/${id}/notes`, { body: { text: note } }), "یادداشت ثبت شد", async () => { setNote(""); await load(); });
        }}>
          <textarea rows={3} value={note} onChange={(e) => setNote(e.target.value)} maxLength={2000} aria-label="متن یادداشت" placeholder="مثلاً قطعه سفارش داده شد" />
          <button className="primary block" disabled={busy || !note.trim()} aria-busy={busy}>ثبت یادداشت</button>
        </form>
      </BottomSheet>

      <BottomSheet open={sheet === "promise"} title="قول تحویل" onClose={close}>
        <PromisePicker busy={busy} onPick={(iso) => act(() => api<CaseDetailView>(`/api/v1/cases/${id}`, { method: "PATCH", body: { promisedAt: iso } }), "قول تحویل ثبت شد", setC)} />
      </BottomSheet>
    </section>
  );
}

/** Jalali-only promise picker: day chips (today / tomorrow / …) + hour, no Gregorian calendar anywhere. */
function PromisePicker({ onPick, busy }: { onPick: (iso: string) => void; busy: boolean }) {
  const [dayOffset, setDayOffset] = useState(0);
  const [hour, setHour] = useState(18);
  const days = Array.from({ length: 7 }, (_, i) => {
    const d = new Date();
    d.setDate(d.getDate() + i);
    const label = i === 0 ? "امروز" : i === 1 ? "فردا" : new Intl.DateTimeFormat("fa-IR-u-ca-persian", { weekday: "long" }).format(d);
    const date = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long" }).format(d);
    return { i, label, date };
  });
  const picked = new Date();
  picked.setDate(picked.getDate() + dayOffset);
  picked.setHours(hour, 0, 0, 0);

  return (
    <div className="promise">
      <div className="chips">
        {days.map((d) => (
          <button key={d.i} type="button" className={`chip-button${dayOffset === d.i ? " active" : ""}`} onClick={() => setDayOffset(d.i)}>
            {d.label} <span className="small">{d.date}</span>
          </button>
        ))}
      </div>
      <Field label="ساعت">
        <select value={hour} onChange={(e) => setHour(Number(e.target.value))}>
          {Array.from({ length: 15 }, (_, i) => 8 + i).map((h) => (
            <option key={h} value={h}>{new Intl.NumberFormat("fa-IR", { minimumIntegerDigits: 2 }).format(h)}:۰۰</option>
          ))}
        </select>
      </Field>
      <p className="muted">{faWeekdayTime.format(picked)}</p>
      <button className="primary block" disabled={busy} aria-busy={busy} onClick={() => onPick(picked.toISOString())}>ثبت قول تحویل</button>
    </div>
  );
}

const SMS_KIND: Record<string, string> = {
  "case.opened": "پیامک پذیرش", "case.ready": "پیامک آماده‌ی تحویل", "case.delivered": "پیامک تحویل",
  "case.link": "پیامک لینک پیگیری", "survey.request": "پیامک نظرسنجی",
};
const STAFF_SMS_KIND: Record<string, string> = {
  "staff.work_finished": "پیامک تأیید کار به استاد",
  "staff.waiting_part": "پیامک انتظار قطعه به کارکنان",
};

/** One vertical process card: icon rail + framed collapsible body.
 *  Default: open for current/done; pass defaultOpen to override (e.g. diagnosis closes once filled).
 *  Colours follow Arte state (done / current / todo), not a rainbow per step. */
function ProcessStep({
  state, icon, kicker, title, badge, badgeTone, action, children, defaultOpen,
}: {
  state: "done" | "current" | "todo";
  icon: ReactNode;
  kicker: string;
  title: string;
  badge: string;
  badgeTone: "good" | "warn" | "subtle";
  action?: ReactNode;
  children: ReactNode;
  /** When set, overrides the default open={state !== "todo"} rule. */
  defaultOpen?: boolean;
}) {
  const open = defaultOpen ?? state !== "todo";
  return (
    <li className={`case-process-item is-${state}`}>
      <div className="case-process-rail" aria-hidden="true">
        <span className="case-process-dot">
          {state === "done" ? <IconCheck size={14} /> : icon}
        </span>
      </div>
      <details className="card case-step-card" open={open}>
        <summary className="case-step-head">
          <span className="case-step-icon">{icon}</span>
          <div className="case-step-titles">
            <span className="case-money-kicker">{kicker}</span>
            <h2 className="case-section-title">{title}</h2>
          </div>
          <span className={`case-step-badge ${badgeTone}`}>{badge}</span>
        </summary>
        {action && <div className="case-step-actions">{action}</div>}
        <div className="case-step-body">{children}</div>
      </details>
    </li>
  );
}

function Collapsible({ title, open, children, tour }: { title: string; open?: boolean; children: ReactNode; tour?: string }) {
  return (
    <details className="card collapsible" open={open} data-tour={tour}>
      <summary>{title}</summary>
      <div className="collapsible-body">{children}</div>
    </details>
  );
}

const ATTRIBUTE_NAMES: Record<string, string> = {
  year: "سال ساخت", color: "رنگ", vin: "شماره شاسی", fuelType: "نوع سوخت", gearbox: "گیربکس",
};

function VehicleAttributes({ attributes }: { attributes: Record<string, string> }) {
  const rows = Object.entries(ATTRIBUTE_NAMES).filter(([k]) => attributes[k]);
  if (rows.length === 0) return null;
  return <Detail label="مشخصات وسیله" value={rows.map(([k, name]) => `${name}: ${attributes[k]}`).join(" · ")} />;
}

function Detail({ label, value }: { label: string; value: string }) {
  return (
    <div className="detail">
      <span className="label">{label}</span>
      <span>{value}</span>
    </div>
  );
}

function CaseEditForm({ c, onDone, offeredServiceKeys }: { c: CaseDetailView; onDone: (updated: CaseDetailView | null) => void; offeredServiceKeys?: string[] | null }) {
  const [problems, setProblems] = useState<string[]>(c.reportedProblems);
  const [services, setServices] = useState<string[]>(c.requestedServices);
  const [request, setRequest] = useState(c.request);
  const [odometer, setOdometer] = useState(c.odometerKm?.toString() ?? "");
  const [estimate, setEstimate] = useState(c.estimatedAmountRials != null ? String(c.estimatedAmountRials / 10) : "");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [itemsAction, setItemsAction] = useState<"detach" | "remove">("detach");
  // Two-way list (doc 45): a title taken off here cancels its service on the case and is recorded in the history.
  const removed = (c.services ?? []).filter((x) => x.status !== "cancelled" && c.requestedServices.includes(x.title) && !services.includes(x.title));

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    const body: Record<string, unknown> = { request, reportedProblems: problems, requestedServices: services };
    if (removed.length > 0) body.removedServicesItemsAction = itemsAction;
    if (odometer) body.odometerKm = Number(odometer);
    if (c.canManage && estimate) body.estimatedAmountRials = Number(estimate) * 10;
    setBusy(true);
    try {
      onDone(await api<CaseDetailView>(`/api/v1/cases/${c.id}`, { method: "PATCH", body }));
    } catch (err) {
      if (err instanceof ApiError) {
        const f = Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k, v[0]]));
        setErrors(Object.keys(f).length ? f : { form: err.message });
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="edit-form" onSubmit={submit} noValidate>
      <div className="field">
        <span className="label">ایراد اعلامی</span>
        <div className="chips">
          {[...new Set([...problemsFor(c.asset?.kind), ...problems])].map((p) => (
            <button type="button" key={p} aria-pressed={problems.includes(p)} className={`chip-button${problems.includes(p) ? " active" : ""}`}
              onClick={() => setProblems(problems.includes(p) ? problems.filter((x) => x !== p) : [...problems, p])}>{p}</button>
          ))}
        </div>
      </div>
      <div className="field">
        <span className="label">خدمات درخواستی</span>
        <ServicePicker value={services} onChange={setServices} kind={c.asset?.kind} offeredServiceKeys={offeredServiceKeys} />
      </div>
      {removed.length > 0 && (
        <div className="notice warn" role="status">
          <p className="small">
            با ذخیره، {removed.map((x) => `«${x.title}»`).join("، ")} از خدمات پرونده هم لغو می‌شود و در تاریخچه ثبت می‌شود. اجرتِ آن از فاکتور حذف می‌شود.
          </p>
          <div className="segmented wide" role="radiogroup" aria-label="کالاهای خدمت حذف‌شده">
            <button type="button" role="radio" aria-checked={itemsAction === "detach"} className={itemsAction === "detach" ? "on" : ""}
              onClick={() => setItemsAction("detach")}>کالاها در فاکتور بماند</button>
            <button type="button" role="radio" aria-checked={itemsAction === "remove"} className={itemsAction === "remove" ? "on" : ""}
              onClick={() => setItemsAction("remove")}>کالاها حذف شود</button>
          </div>
        </div>
      )}
      <Field label="شرح مشتری" error={errors.request}>
        <textarea value={request} onChange={(e) => setRequest(e.target.value)} maxLength={2000} rows={3} />
      </Field>
      <Field label="کیلومتر" error={errors.odometerKm}>
        <NumberInput value={odometer} onChange={setOdometer} max={7} />
      </Field>
      {c.canManage && (
        <Field label="برآورد هزینه" error={errors.estimatedAmountRials}>
          <NumberInput value={estimate} onChange={setEstimate} max={12} suffix="تومان" />
        </Field>
      )}
      {errors.form && <span className="error" role="alert">{errors.form}</span>}
      <div className="actions">
        <button className="primary" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        <button type="button" onClick={() => onDone(null)}>انصراف</button>
      </div>
    </form>
  );
}

function CaseServicesBlock({
  caseId, services, canAdd, canSeeCost, act, busy, onReload,
}: {
  caseId: string;
  services: CaseServiceView[];
  canAdd: boolean;
  canSeeCost: boolean;
  busy: boolean;
  onReload: () => void;
  act: <T>(work: () => Promise<T>, ok: string, after?: (r: T) => void) => Promise<void>;
}) {
  const [openId, setOpenId] = useState<string | null>(null);
  const [detail, setDetail] = useState<CaseServiceDetail | null>(null);
  const [detailBusy, setDetailBusy] = useState(false);
  const [staff, setStaff] = useState<Assignable[]>([]);
  const [sheet, setSheet] = useState<"assign" | "assign-all" | "assign-all-confirm" | "performer" | "note" | "add" | "addFree" | "void" | "cancel" | "items" | null>(null);
  const [assignAllTarget, setAssignAllTarget] = useState<string | null>(null);
  const [voidTarget, setVoidTarget] = useState<string | null>(null);
  const [voidReason, setVoidReason] = useState("");
  const [cancelReason, setCancelReason] = useState("");
  const [itemsAction, setItemsAction] = useState<"detach" | "remove">("detach");
  const [priceDigits, setPriceDigits] = useState("");
  const [newTitle, setNewTitle] = useState("");
  const [newPrice, setNewPrice] = useState("");
  const [workNote, setWorkNote] = useState("");
  const [myNote, setMyNote] = useState("");
  const [noteBusy, setNoteBusy] = useState(false);

  const loadDetail = async (serviceId: string) => {
    setDetailBusy(true);
    try {
      const d = await api<CaseServiceDetail>(`/api/v1/cases/${caseId}/services/${serviceId}`);
      setDetail(d);
      setPriceDigits(d.agreedPriceRials != null ? String(Math.round(d.agreedPriceRials / 10)) : "");
      const mine = (d.performers ?? []).find((p) => p.isActive && p.membershipId === d.access.membershipId);
      setMyNote(mine?.workNote ?? "");
    } catch {
      setDetail(null);
    } finally {
      setDetailBusy(false);
    }
  };

  const openService = async (s: CaseServiceView) => {
    if (openId === s.id) { setOpenId(null); setDetail(null); return; }
    setOpenId(s.id);
    setDetail(null);
    if (s.summaryOnly || s.access.summaryOnly) return;
    await loadDetail(s.id);
  };

  useEffect(() => {
    const needStaff = services.some((s) => s.access.canAssign || s.access.canRecordPerformer || s.access.canManage);
    if (!needStaff && !canAdd) return;
    if (staff.length > 0) return;
    api<Assignable[]>(`/api/v1/cases/${caseId}/services/assignable`)
      .then(setStaff)
      .catch(() => api<Assignable[]>("/api/v1/staff/assignable").then(setStaff).catch(() => {}));
  }, [caseId, services, canAdd, staff.length]);

  const reloadOpen = async (serviceId: string) => {
    onReload();
    await loadDetail(serviceId);
  };

  const setStatus = (serviceId: string, status: string, reason?: string) =>
    act(
      () => api(`/api/v1/cases/${caseId}/services/${serviceId}/status`, { method: "POST", body: { status, reason } }),
      "وضعیت خدمت ثبت شد",
      () => { void reloadOpen(serviceId); },
    );

  const savePrice = (s: CaseServiceView) => {
    const toman = Number(toLatinDigits(priceDigits).replace(/\D/g, "") || "0");
    const rials = toman * 10;
    act(
      () => api(`/api/v1/cases/${caseId}/services/${s.id}`, { method: "PATCH", body: { agreedPriceRials: rials, version: detail?.version ?? s.version } }),
      "مبلغ خدمت ذخیره شد",
      () => { void reloadOpen(s.id); },
    );
  };

  // Grouped by who picked the work up (doc 45 §3): one heading per person, unassigned first so it is not forgotten.
  const active = services.filter((s) => s.status !== "cancelled");
  const cancelled = services.filter((s) => s.status === "cancelled");
  const groups = (() => {
    const map = new Map<string, { key: string; name: string; items: CaseServiceView[] }>();
    for (const s of active) {
      const people = s.summaryOnly || s.access.summaryOnly ? [] : (s.activeAssignees ?? []);
      const key = people.length === 0 ? (s.summaryOnly || s.access.summaryOnly ? "hidden" : "none") : people.map((p) => p.membershipId).join("+");
      const name = people.length === 0
        ? (key === "hidden" ? "کارهای دیگر" : "بدون مسئول")
        : people.map((p) => p.name).filter(Boolean).join("، ");
      if (!map.has(key)) map.set(key, { key, name, items: [] });
      map.get(key)!.items.push(s);
    }
    const order = (k: string) => (k === "none" ? 0 : k === "hidden" ? 2 : 1);
    return [...map.values()].sort((x, y) => order(x.key) - order(y.key));
  })();
  const openSvc = services.find((s) => s.id === openId) ?? null;

  const renderService = (s: CaseServiceView) => {
    const open = openId === s.id;
    const summary = !!(s.summaryOnly || s.access.summaryOnly);
    const isCancelled = s.status === "cancelled";
    const d = open && detail?.id === s.id ? detail : null;
    return (
      <li key={s.id} className={`case-service-card${isCancelled ? " svc-cancelled" : ""}`}>
        <button type="button" className="case-service-head" onClick={() => void openService(s)} aria-expanded={open}>
          <span className="case-service-title">{s.title}</span>
          <Badge tone={SERVICE_TONE[s.status] ?? "neutral"}>{CASE_SERVICE_STATUS[s.status] ?? s.status}</Badge>
          {!isCancelled && <span className="muted small">{formatNumber(s.progressPercent)}٪</span>}
        </button>
        {summary && (
          <p className="muted small case-service-assignee">
            {(s.activeAssignees?.length ?? 0) > 0
              ? `مسئول: ${(s.activeAssignees ?? []).map((p) => p.name).filter(Boolean).join("، ")}`
              : "بدون مسئول"}
          </p>
        )}
        {open && !summary && (
          <div className="case-service-detail">
            {detailBusy && <Skeleton variant="lines" count={3} label="در حال بارگذاری جزئیات خدمت" />}
            {!detailBusy && d && (
              <>
                {d.description && <p className="small">{d.description}</p>}
                {isCancelled ? (
                  <div className="actions tight">
                    {d.access.canManage && (
                      <button type="button" className="secondary" disabled={busy} aria-busy={busy}
                        onClick={() => act(
                          () => api(`/api/v1/cases/${caseId}/services/${s.id}/restore`, { method: "POST", body: { version: d.version } }),
                          "خدمت بازگردانی شد",
                          () => { void reloadOpen(s.id); },
                        )}>
                        {busy ? "در حال بازگردانی…" : "بازگردانی خدمت"}
                      </button>
                    )}
                  </div>
                ) : (
                  <>
                    {d.access.canEditPrice && (
                      <div className="case-service-price">
                        <Field label="مبلغ فروش خدمت (تومان)">
                          <NumberInput value={priceDigits} onChange={setPriceDigits} suffix="تومان" />
                          <button type="button" className="secondary" disabled={busy} aria-busy={busy} onClick={() => savePrice(s)}>
                            {busy ? "در حال ذخیره…" : "ذخیره مبلغ"}
                          </button>
                        </Field>
                      </div>
                    )}

                    <div className="svc-items-block">
                      <div className="inv-section-head tight">
                        <h3 className="inv-section-title">کالا و اجرت</h3>
                        {(d.items?.length ?? 0) > 0 && (
                          <span className="inv-pill">{formatNumber(d.items!.length)} ردیف</span>
                        )}
                      </div>
                      {(d.items?.length ?? 0) === 0 ? (
                        <p className="muted small">ردیفی ثبت نشده.</p>
                      ) : (
                        <ul className="inv-items">
                          {d.items!.map((it) => {
                            const performer = (d.activePerformers ?? []).map((p) => p.name).filter(Boolean).join("، ");
                            const meta = [
                              it.kind === "part" ? `کالا${it.quantity !== 1 ? ` ${formatNumber(it.quantity)} عدد` : ""}` : "اجرت و خدمات",
                              performer || undefined,
                              it.status === "needed" ? "هنوز نصب نشده" : undefined,
                              it.supplier === "customer" ? "کالای مشتری" : undefined,
                            ].filter(Boolean).join("، ");
                            return (
                              <li key={it.id}>
                                <div className="inv-item">
                                  <span className="inv-item-main">
                                    <span className={`inv-kind-dot kind-${it.kind === "part" ? "part" : "labor"}`} aria-hidden="true">
                                      {it.kind === "part" ? "ک" : "ا"}
                                    </span>
                                    <span className="inv-item-copy">
                                      <strong className="inv-item-title">{it.title}</strong>
                                      {meta && <span className="muted small">{meta}</span>}
                                    </span>
                                    {it.lineTotalRials != null && (
                                      <strong className="inv-item-total font-num">{tomanFmt(it.lineTotalRials)}</strong>
                                    )}
                                  </span>
                                </div>
                              </li>
                            );
                          })}
                        </ul>
                      )}
                      {canAdd && (
                        <div className="quick-actions inv-actions">
                          <button type="button" disabled={busy} onClick={() => setSheet("items")}>+ ثبت کالا</button>
                        </div>
                      )}
                    </div>

                    {d.access.canSeeOwnExpectedWage && (d.performers ?? []).some((p) => p.isActive && p.expectedWageRials != null) && (
                      <p className="muted small">
                        حق‌الزحمه: {(d.performers ?? []).filter((p) => p.isActive && p.expectedWageRials != null)
                          .map((p) => `${p.name} ${tomanFmt(p.expectedWageRials!)}${p.wageGranted ? " ✓" : ""}`)
                          .join(" · ")}
                      </p>
                    )}
                    <div className="actions tight">
                      {d.access.canWork && (d.status === "registered" || d.status === "ready") && (
                        <button type="button" className="primary" disabled={busy} aria-busy={busy} onClick={() => setStatus(s.id, "in_progress")}>شروع کار</button>
                      )}
                      {d.access.canWork && d.status === "in_progress" && (
                        <button type="button" className="primary" disabled={busy} aria-busy={busy} onClick={() => setStatus(s.id, "awaiting_review")}>ارسال برای بررسی</button>
                      )}
                      {d.access.canManage && d.status === "awaiting_review" && (
                        <button type="button" className="primary" disabled={busy} aria-busy={busy} onClick={() => setStatus(s.id, "approved")}>تأیید خدمت</button>
                      )}
                      {d.access.canManage && d.status === "approved" && (
                        <button type="button" className="secondary" disabled={busy} aria-busy={busy} onClick={() => setStatus(s.id, "returned_for_fix")}>برگشت برای اصلاح</button>
                      )}
                      {d.access.canAssign && (
                        <button type="button" className="secondary" disabled={busy} onClick={() => setSheet("assign")}>
                          {(s.activeAssignees?.length ?? 0) > 0 ? "تغییر مسئول انجام" : "مسئول انجام"}
                        </button>
                      )}
                      {d.access.canWork && (
                        <button type="button" className="secondary" disabled={busy} onClick={() => setSheet("note")}>
                          یادداشت{myNote.trim() ? " · ثبت‌شده" : ""}
                        </button>
                      )}
                    </div>
                    {((d.assignments?.length ?? 0) > 0 || (d.performers?.length ?? 0) > 0 || (d.events?.length ?? 0) > 0) && (
                      <details className="case-service-history">
                        <summary>تاریخچه</summary>
                        {(d.assignments?.length ?? 0) > 0 && (
                          <ul>
                            {(d.assignments ?? []).map((a) => (
                              <li key={`a-${a.id}`} className="small muted">
                                سپردن · {a.name} · {a.isActive ? "فعال" : "برداشته"} · {faShort.format(new Date(a.assignedAt))}
                              </li>
                            ))}
                          </ul>
                        )}
                        {(d.performers?.length ?? 0) > 0 && (
                          <ul>
                            {(d.performers ?? []).map((p) => (
                              <li key={`p-${p.id}`} className="small">
                                انجام · {p.name} · {p.isActive ? "فعال" : `باطل: ${p.voidReason ?? ""}`} · {faShort.format(new Date(p.recordedAt))}
                                {p.isActive && d.access.canManage && !p.wageGranted && (
                                  <button type="button" className="danger" disabled={busy} onClick={() => { setVoidTarget(p.id); setVoidReason(""); setSheet("void"); }}>ابطال</button>
                                )}
                              </li>
                            ))}
                          </ul>
                        )}
                        {(d.events?.length ?? 0) > 0 && (
                          <ul>
                            {(d.events ?? []).map((e) => (
                              <li key={`e-${e.id}`} className="small muted">
                                {CASE_SERVICE_EVENT[e.type] ?? e.type} · {faShort.format(new Date(e.occurredAt))}
                              </li>
                            ))}
                          </ul>
                        )}
                      </details>
                    )}
                    {d.access.canManage && (
                      <button type="button" className="block delete-case" disabled={busy}
                        onClick={() => { setCancelReason(""); setItemsAction("detach"); setSheet("cancel"); }}>
                        لغو این خدمت
                      </button>
                    )}
                  </>
                )}
              </>
            )}
          </div>
        )}
      </li>
    );
  };

  const canAssignAll = canAdd && active.some((s) => s.access.canAssign);
  const needsReassignConfirm = (membershipId: string) =>
    active.some((s) => {
      const people = s.activeAssignees ?? [];
      if (people.length === 0) return false;
      return !(people.length === 1 && people[0]!.membershipId === membershipId);
    });
  const runAssignAll = (membershipId: string) => {
    const name = staff.find((s) => s.id === membershipId)?.name ?? "همکار";
    void act(
      () => api<{ assignedCount: number; skippedWageCount: number; unchangedCount: number }>(
        `/api/v1/cases/${caseId}/services/assign-all`,
        { method: "POST", body: { membershipId } },
      ),
      `خدمات به ${name} سپرده شد`,
      () => {
        setSheet(null);
        setAssignAllTarget(null);
        onReload();
      },
    );
  };

  return (
    <section className="card case-services" aria-labelledby="case-services-title">
      <SectionHead id="case-services-title" title="خدمات پرونده"
        action={(canAdd || canAssignAll) ? (
          <div className="actions tight">
            {canAssignAll && (
              <button type="button" className="secondary" disabled={busy} onClick={() => { setAssignAllTarget(null); setSheet("assign-all"); }}>
                همه به یک نفر
              </button>
            )}
            {canAdd && (
              <button type="button" className="secondary" disabled={busy} onClick={() => setSheet("add")}>+ افزودن خدمت</button>
            )}
          </div>
        ) : undefined} />
      {active.length === 0 ? (
        <div className="empty-state compact">
          <p className="muted small">هنوز خدمتی برای این پرونده ثبت نشده. هر کار را یک خدمت کنید تا مسئول، مبلغ و کالای خودش را داشته باشد.</p>
          {canAdd && <button type="button" className="primary" onClick={() => setSheet("add")}>افزودن اولین خدمت</button>}
        </div>
      ) : (
        groups.map((g) => (
          <div key={g.key} className="svc-group" role="group" aria-label={g.name}>
            <div className={`svc-group-head${g.key === "none" ? " unassigned" : ""}`}>
              <span className="avatar" aria-hidden="true">{g.key === "none" ? "؟" : g.name.trim().charAt(0)}</span>
              <strong>{g.name}</strong>
              <span className="muted">({formatNumber(g.items.length)} کار)</span>
            </div>
            <ul className="case-services-list">{g.items.map(renderService)}</ul>
          </div>
        ))
      )}
      {cancelled.length > 0 && (
        <details className="case-service-history svc-cancelled-list">
          <summary>لغوشده‌ها ({formatNumber(cancelled.length)})</summary>
          <ul className="case-services-list">{cancelled.map(renderService)}</ul>
        </details>
      )}

      <SelectSheet
        open={sheet === "assign" && !!openId}
        title="سپردن خدمت به…"
        onClose={() => setSheet(null)}
        busy={busy}
        value={detail?.activeAssignees?.[0]?.membershipId}
        items={staff.map((s) => ({ value: s.id, label: s.name, group: ROLE_NAMES[s.role] ?? s.role }))}
        noneLabel="بدون مسئول"
        onSelect={(v) => {
          if (!openId) return;
          const membershipIds = v ? [v] : [];
          act(
            () => api(`/api/v1/cases/${caseId}/services/${openId}/assign`, { method: "POST", body: { membershipIds } }),
            v ? "کار سپرده شد" : "مسئول برداشته شد",
            () => { setSheet(null); void reloadOpen(openId); },
          );
        }}
      />

      <SelectSheet
        open={sheet === "assign-all"}
        title="همه‌ی خدمات به…"
        onClose={() => setSheet(null)}
        busy={busy}
        value={assignAllTarget}
        items={staff.map((s) => ({ value: s.id, label: s.name, group: ROLE_NAMES[s.role] ?? s.role }))}
        onSelect={(v) => {
          if (!v) return;
          if (needsReassignConfirm(v)) {
            setAssignAllTarget(v);
            setSheet("assign-all-confirm");
            return;
          }
          runAssignAll(v);
        }}
      />

      <BottomSheet open={sheet === "assign-all-confirm" && !!assignAllTarget} title="سپردن دوباره؟"
        onClose={() => { if (!busy) { setSheet(null); setAssignAllTarget(null); } }}
        footer={(
          <button type="button" className="primary block" disabled={busy} aria-busy={busy}
            onClick={() => assignAllTarget && runAssignAll(assignAllTarget)}>
            {busy ? "در حال سپردن…" : "بله، همه به این نفر"}
          </button>
        )}>
        <p className="muted small">
          بعضی خدمات الان مسئول دیگری دارند. با تأیید، همه‌ی خدمات لغونشده (جز خدمتی که دستمزدش ثبت شده) به{" "}
          <strong>{staff.find((s) => s.id === assignAllTarget)?.name ?? "این همکار"}</strong> سپرده می‌شود.
        </p>
      </BottomSheet>

      <BottomSheet open={sheet === "note" && !!openId} title="یادداشت خدمت" onClose={() => setSheet(null)}
        footer={(
          <button
            type="button"
            className="primary block"
            disabled={busy || noteBusy}
            aria-busy={noteBusy}
            onClick={() => {
              if (!openId) return;
              setNoteBusy(true);
              void act(
                () => api(`/api/v1/cases/${caseId}/services/${openId}/my-note`, { method: "PUT", body: { workNote: myNote.trim() || null } }),
                "یادداشت خدمت ذخیره شد",
                () => { setSheet(null); void loadDetail(openId); },
              ).finally(() => setNoteBusy(false));
            }}
          >
            {noteBusy ? "در حال ذخیره…" : "ذخیره یادداشت"}
          </button>
        )}>
        <p className="muted small">اختیاری؛ فقط برای خودتان و مسئول پرونده دیده می‌شود.</p>
        <Field label="متن یادداشت">
          <textarea value={myNote} onChange={(e) => setMyNote(e.target.value)} maxLength={500} rows={4}
            placeholder="نکته‌ای دربارهٔ همین خدمت…" />
        </Field>
      </BottomSheet>

      <BottomSheet open={sheet === "performer" && !!openId} title="ثبت انجام‌دهنده" onClose={() => setSheet(null)}>
        <p className="muted small">برای مسئول فروشگاه: اگر انجام‌دهنده با مسئول فرق دارد اینجا ثبت کنید. خودِ تکنسین با «شروع کار» به‌عنوان انجام‌دهنده ثبت می‌شود.</p>
        <Field label="یادداشت کار (اختیاری)">
          <input value={workNote} onChange={(e) => setWorkNote(e.target.value)} maxLength={500} />
        </Field>
        <div className="sheet-options">
          {staff.map((s) => (
            <SheetOption
              key={s.id}
              label={s.name}
              disabled={busy}
              onClick={() => {
                if (!openId) return;
                act(
                  () => api(`/api/v1/cases/${caseId}/services/${openId}/performers`, {
                    method: "POST", body: { membershipId: s.id, workNote: workNote.trim() || null },
                  }),
                  "انجام‌دهنده ثبت شد",
                  () => { setSheet(null); void reloadOpen(openId); },
                );
              }}
            />
          ))}
        </div>
      </BottomSheet>

      <BottomSheet open={sheet === "void" && !!openId && !!voidTarget} title="ابطال انجام‌دهنده" onClose={() => setSheet(null)}
        footer={(
          <button
            type="button"
            className="primary block"
            disabled={busy || voidReason.trim().length === 0}
            aria-busy={busy}
            onClick={() => {
              if (!openId || !voidTarget) return;
              act(
                () => api(`/api/v1/cases/${caseId}/services/${openId}/performers/${voidTarget}/void`, {
                  method: "POST", body: { reason: voidReason.trim() },
                }),
                "انجام‌دهنده باطل شد",
                () => { setSheet(null); setVoidTarget(null); void reloadOpen(openId); },
              );
            }}
          >
            {busy ? "در حال ابطال…" : "ثبت ابطال"}
          </button>
        )}>
        <Field label="دلیل ابطال">
          <input value={voidReason} onChange={(e) => setVoidReason(e.target.value)} maxLength={500} autoFocus />
        </Field>
      </BottomSheet>

      <BottomSheet open={sheet === "cancel" && !!openSvc} title={openSvc ? `لغو «${openSvc.title}»` : "لغو خدمت"} onClose={() => setSheet(null)}
        footer={(
          <button
            type="button"
            className="danger block"
            disabled={busy || cancelReason.trim().length === 0}
            aria-busy={busy}
            onClick={() => {
              if (!openSvc) return;
              const id = openSvc.id;
              act(
                () => api(`/api/v1/cases/${caseId}/services/${id}/status`, {
                  method: "POST", body: { status: "cancelled", reason: cancelReason.trim(), itemsAction, version: detail?.version },
                }),
                "خدمت لغو شد و از درخواست مشتری هم برداشته شد",
                () => { setSheet(null); void reloadOpen(id); },
              );
            }}
          >
            {busy ? "در حال لغو…" : "لغو خدمت"}
          </button>
        )}>
        <p className="muted small">خدمت از لیست خدمات و از «خدمات درخواستی» مشتری برداشته می‌شود و در تاریخچهٔ پرونده ثبت می‌شود. اجرت همین خدمت از فاکتور حذف می‌شود. بعداً می‌توانید بازگردانی کنید.</p>
        <Field label="دلیل لغو">
          <input value={cancelReason} onChange={(e) => setCancelReason(e.target.value)} maxLength={500} placeholder="مثلاً انصراف مشتری" />
        </Field>
        {(detail?.items ?? []).some((i) => i.kind !== "labor") && (
          <div className="field">
            <span className="label">کالاهای این خدمت</span>
            <div className="segmented wide" role="radiogroup" aria-label="کالاهای این خدمت">
              <button type="button" role="radio" aria-checked={itemsAction === "detach"} className={itemsAction === "detach" ? "on" : ""}
                onClick={() => setItemsAction("detach")}>در فاکتور بماند</button>
              <button type="button" role="radio" aria-checked={itemsAction === "remove"} className={itemsAction === "remove" ? "on" : ""}
                onClick={() => setItemsAction("remove")}>از فاکتور حذف شود</button>
            </div>
            <p className="hint">«بماند» یعنی کالا روی فاکتور می‌ماند و فقط از این خدمت جدا می‌شود (مثلاً قطعه‌ای که نصب شده).</p>
          </div>
        )}
      </BottomSheet>

      <MultiCatalogSheet
        open={sheet === "add"}
        mode="services"
        canSeeCost={canSeeCost}
        busy={busy}
        onClose={() => setSheet(null)}
        onFreePart={() => { setNewTitle(""); setNewPrice(""); setSheet("addFree"); }}
        onAdd={(lines) => act(
          () => api(`/api/v1/cases/${caseId}/services/batch`, { method: "POST", body: { services: lines } }),
          `${formatNumber(lines.length)} خدمت افزوده شد`,
          () => { setSheet(null); onReload(); },
        )}
      />

      <MultiCatalogSheet
        open={sheet === "items" && !!openSvc}
        canSeeCost={canSeeCost}
        busy={busy}
        services={openSvc ? [{ id: openSvc.id, title: openSvc.title }] : []}
        serviceId={openSvc?.id ?? null}
        lockService
        onClose={() => setSheet(null)}
        onAdd={(lines) => act(
          () => api(`/api/v1/cases/${caseId}/items/batch`, { method: "POST", body: { lines } }),
          `${formatNumber(lines.length)} قلم برای این خدمت ثبت شد`,
          () => { setSheet(null); if (openSvc) void reloadOpen(openSvc.id); },
        )}
      />

      <BottomSheet open={sheet === "addFree"} title="خدمت خارج از لیست" onClose={() => setSheet(null)}
        footer={(
          <button
            type="button"
            className="primary block"
            disabled={busy || newTitle.trim().length === 0}
            aria-busy={busy}
            onClick={() => {
              const toman = Number(toLatinDigits(newPrice).replace(/\D/g, "") || "0");
              act(
                () => api(`/api/v1/cases/${caseId}/services`, {
                  method: "POST",
                  body: { title: newTitle.trim(), agreedPriceRials: toman > 0 ? toman * 10 : null },
                }),
                "خدمت افزوده شد",
                () => { setSheet(null); setNewTitle(""); setNewPrice(""); onReload(); },
              );
            }}
          >
            {busy ? "در حال ثبت…" : "ثبت خدمت"}
          </button>
        )}>
        <Field label="عنوان خدمت">
          <input value={newTitle} onChange={(e) => setNewTitle(e.target.value)} maxLength={120} autoFocus />
        </Field>
        <Field label="مبلغ فروش (تومان، اختیاری)">
          <NumberInput value={newPrice} onChange={setNewPrice} suffix="تومان" />
        </Field>
      </BottomSheet>
    </section>
  );
}

/** Focused sheet for workshop diagnosis text (checklist stays on the process step). */
function DiagnosisForm({ c, onDone }: { c: CaseDetailView; onDone: (updated: CaseDetailView | null) => void }) {
  const [diagnosis, setDiagnosis] = useState(c.diagnosis ?? "");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    try {
      onDone(await api<CaseDetailView>(`/api/v1/cases/${c.id}`, { method: "PATCH", body: { diagnosis } }));
    } catch (err) {
      if (err instanceof ApiError) {
        const f = Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k, v[0]]));
        setErrors(Object.keys(f).length ? f : { form: err.message });
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="edit-form" onSubmit={submit} noValidate>
      <p className="muted small">نتیجهٔ بررسی فنی را بنویسید تا در پرونده دیده شود. چک‌لیست بازدید را همان‌جا در کارت مرحله تیک بزنید.</p>
      <Field label="نتیجه عیب‌یابی" error={errors.diagnosis}>
        <textarea value={diagnosis} onChange={(e) => setDiagnosis(e.target.value)} maxLength={4000} rows={5} autoFocus />
      </Field>
      {errors.form && <span className="error" role="alert">{errors.form}</span>}
      <div className="actions">
        <button className="primary" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
        <button type="button" onClick={() => onDone(null)}>انصراف</button>
      </div>
    </form>
  );
}
