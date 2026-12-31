import { useEffect, useMemo, useState, type ReactNode } from "react";
import { ApiError, api } from "./api";
import { Badge, SectionHead, Skeleton } from "./design";
import { ROLE_NAMES, caseCode } from "./labels";
import { SubPage } from "./settings";
import { StaffPayBlock } from "./staffPay";
import { StarRow, scoreText } from "./survey";
import { formatNumber } from "./ui";

type Screen =
  | { name: "hub" }
  | { name: "profit" }
  | { name: "work" }
  | { name: "satisfaction" }
  | { name: "losses" }
  | { name: "received" }
  | { name: "deposits" }
  | { name: "sources" }
  | { name: "pay" }
  | { name: "staff"; id: string };

type Overview = {
  profit: { approximateProfitRials: number; salesRials: number; costsRials: number } | null;
  work: { deliveredCount: number; servicesCount: number; openCount: number };
  satisfaction: { satisfiedPercent: number | null; average: number | null; lowUnanswered: number; responseRatePercent: number | null } | null;
  losses: { totalRials: number; customerDamageCount: number; shopLossCount: number; compensationCount: number; returnCount: number };
  receivedRials: number;
  receivablesRials: number;
};

type ProfitReport = {
  note: string;
  salesRials: number;
  laborAndServicesRials: number;
  partsSalesRials: number;
  partsCostRials: number | null;
  grossProfitRials: number | null;
  staffPayRials: number;
  shopLossRials: number;
  approximateProfitRials: number | null;
  missingPurchasePriceCount: number | null;
  discountRials: number;
  cases: { total: number; items: { caseId: string; number: number; customer: string | null; salesRials: number; costRials: number | null; profitRials: number | null }[] };
};

type CaseRef = { caseId: string; number: number; customer: string | null; at: string | null; detail: string | null };

type WorkReport = {
  opened: number; delivered: number; open: number; returned: number; cancelled: number;
  openedCases: { total: number; items: CaseRef[] };
  deliveredCases: { total: number; items: CaseRef[] };
  openCases: { total: number; items: CaseRef[] };
  returnedCases: { total: number; items: CaseRef[] };
  cancelledCases: { total: number; items: CaseRef[] };
  byService: { title: string; count: number; salesRials: number }[];
  byStaff: {
    membershipId: string; name: string; role: string;
    completedServices: number; completedCases: number; caseIds: string[];
    surveyResponses: number; averageScore: number | null; satisfiedPercent: number | null;
    incomeRials: number; commissionRials: number; fixedSalaryRials: number; bonusRials: number; deductionRials: number;
  }[];
  reportedProblems: { title: string; count: number }[];
  foundProblems: { title: string; count: number }[];
};

type SatisfactionReport = {
  enabled: boolean; sent: number; responses: number; responseRatePercent: number | null;
  average: number | null; satisfiedPercent: number | null; lowUnanswered: number;
  distribution: { stars: number; count: number }[];
  questions: { question: string; average: number; responses: number }[];
  staff: { membershipId: string; name: string; responses: number; average: number | null; satisfiedPercent: number | null }[];
  low: { id: string; number: number; customer: string | null; score: number | null; comment: string | null; followed: boolean }[];
};

type LossesReport = {
  customerDamages: {
    count: number; pledgedRials: number; compensatedRials: number; remainingRials: number;
    items: { id: string; caseId: string; number: number; customer: string | null; pledgedRials: number; compensatedRials: number; remainingRials: number }[];
  };
  compensationCost: { totalRials: number | null; items: { id: string; caseId: string; number: number; title: string; costRials: number | null }[] };
  shopLosses: {
    countedInProfitRials: number;
    byResponsible: { responsibleMembershipId: string; responsibleName: string | null; amountRials: number; count: number }[];
    items: { id: string; caseId: string | null; number: number | null; amountRials: number; responsibleName: string | null; internalNote: string | null; linkedToCompensation: boolean }[];
  };
  warranty: {
    returnedCount: number; payRials: number;
    returns: { caseId: string; number: number; customer: string | null; returnReason: string | null }[];
    bonuses: { id: string; name: string | null; amountRials: number; title: string; caseId: string | null }[];
  };
};

const jalaliDay = new Intl.DateTimeFormat("en-u-ca-persian-nu-latn", { day: "numeric" });
const midnight = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
const addDays = (d: Date, n: number) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);
function jalaliMonthStart(d: Date) {
  let x = midnight(d);
  while (Number(jalaliDay.format(x)) !== 1) x = addDays(x, -1);
  return x;
}
function nextJalaliMonth(start: Date) {
  let x = addDays(midnight(start), 1);
  while (Number(jalaliDay.format(x)) !== 1) x = addDays(x, 1);
  return x;
}
function daysOfJalaliMonth(start: Date) {
  const days: Date[] = [];
  let x = midnight(start);
  do { days.push(x); x = addDays(x, 1); } while (Number(jalaliDay.format(x)) !== 1);
  return days;
}

const PERIODS = [
  { key: "today", label: "امروز", range: (now: Date) => [midnight(now), addDays(midnight(now), 1)] as [Date, Date] },
  { key: "week", label: "این هفته", range: (now: Date) => [addDays(midnight(now), -((now.getDay() + 1) % 7)), addDays(midnight(now), 1)] as [Date, Date] },
  { key: "month", label: "این ماه", range: (now: Date) => [jalaliMonthStart(now), addDays(midnight(now), 1)] as [Date, Date] },
  { key: "last", label: "ماه قبل", range: (now: Date) => { const start = jalaliMonthStart(now); return [jalaliMonthStart(addDays(start, -1)), start] as [Date, Date]; } },
  { key: "custom", label: "سفارشی", range: null },
] as const;

const toman = (rials: number) => `${formatNumber(Math.round(rials / 10))} تومان`;
const monthName = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { month: "long", year: "numeric" });
const dayChipLabel = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { weekday: "short", day: "numeric", month: "short" });

const TITLES: Record<Exclude<Screen["name"], "staff">, string> = {
  hub: "گزارش‌ها",
  profit: "سود تقریبی",
  work: "کار انجام‌شده",
  satisfaction: "رضایت مشتری",
  losses: "خسارت و زیان",
  received: "دریافتی",
  deposits: "بیعانه‌ها",
  sources: "راه آشنایی مشتریان",
  pay: "دستمزد",
};

function useReport<T>(path: string, from: Date, to: Date, extra = "") {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [tick, setTick] = useState(0);
  useEffect(() => {
    let alive = true;
    setBusy(true);
    setData(null);
    setError(null);
    const q = new URLSearchParams({ from: from.toISOString(), to: to.toISOString() });
    if (extra) for (const [k, v] of new URLSearchParams(extra)) q.set(k, v);
    api<T>(`${path}?${q}`)
      .then((d) => { if (alive) setData(d); })
      .catch((err) => { if (alive) setError(err instanceof ApiError ? err.message : "خطا در بارگذاری"); })
      .finally(() => { if (alive) setBusy(false); });
    return () => { alive = false; };
  }, [path, from.getTime(), to.getTime(), extra, tick]);
  return { data, error, busy, retry: () => setTick((n) => n + 1) };
}

function LoadBox({ busy, error, onRetry, children }: { busy: boolean; error: string | null; onRetry: () => void; children: ReactNode }) {
  if (error) return (
    <>
      <p className="error" role="alert">{error}</p>
      <button type="button" onClick={onRetry} disabled={busy} aria-busy={busy}>{busy ? "در حال بارگذاری…" : "تلاش دوباره"}</button>
    </>
  );
  if (!children) return <Skeleton variant="cards" count={4} label="در حال بارگذاری گزارش" />;
  return <>{children}</>;
}

function CaseList({ rows, empty, onOpenCase }: { rows: CaseRef[]; empty: string; onOpenCase: (id: string) => void }) {
  if (rows.length === 0) return <p className="muted small">{empty}</p>;
  return (
    <div className="settings-list">
      {rows.map((r) => (
        <button type="button" key={r.caseId} className="settings-row" onClick={() => onOpenCase(r.caseId)}>
          <span className="settings-row-text">
            <span>{r.customer ?? "مشتری"}</span>
            <span className="muted small">
              <span className="case-code" dir="ltr">{caseCode(r.number)}</span>
              {r.detail ? ` · ${r.detail}` : ""}
            </span>
          </span>
          <span className="muted" aria-hidden="true">‹</span>
        </button>
      ))}
    </div>
  );
}

/** Four cards for the period, each opening its own page. Workshop-today stays on the home queue. */
export function ReportsPage({ onBack, onReceivables, onOpenCase, canManageStaff }: {
  onBack: () => void; onReceivables: () => void; onOpenCase: (id: string) => void; canManageStaff: boolean;
}) {
  const now = new Date();
  const [period, setPeriod] = useState<(typeof PERIODS)[number]["key"]>("month");
  const [customFrom, setCustomFrom] = useState(() => jalaliMonthStart(now));
  const [customTo, setCustomTo] = useState(() => midnight(now));
  const [chipMonth, setChipMonth] = useState(() => jalaliMonthStart(now));
  const [screen, setScreen] = useState<Screen>({ name: "hub" });

  const [from, to] = useMemo(() => {
    if (period === "custom") {
      const a = midnight(customFrom);
      const b = midnight(customTo);
      const start = a <= b ? a : b;
      const endDay = a <= b ? b : a;
      return [start, addDays(endDay, 1)] as [Date, Date];
    }
    return PERIODS.find((p) => p.key === period)!.range!(now);
  }, [period, customFrom.getTime(), customTo.getTime()]);

  const subtitle = period === "custom"
    ? `${monthName.format(from)} ← ${monthName.format(addDays(to, -1))}`
    : period === "month" || period === "last" ? monthName.format(from) : PERIODS.find((p) => p.key === period)!.label;

  const title = screen.name === "staff" ? "کار همکار" : TITLES[screen.name];
  const back = screen.name === "hub" ? onBack : () => setScreen({ name: "hub" });
  const earliestMonth = jalaliMonthStart(addDays(midnight(now), -400));
  const canPrev = chipMonth.getTime() > earliestMonth.getTime();
  const nextMonth = nextJalaliMonth(chipMonth);
  const canNext = nextMonth.getTime() <= midnight(now).getTime();

  return (
    <SubPage title={title} onBack={back} backLabel={screen.name === "hub" ? "تنظیمات" : "گزارش‌ها"}>
      {screen.name === "hub" && (
        <>
          <div className="segmented wide" role="radiogroup" aria-label="بازه">
            {PERIODS.map((p) => (
              <button type="button" key={p.key} role="radio" aria-checked={period === p.key} className={period === p.key ? "on" : ""} onClick={() => setPeriod(p.key)}>{p.label}</button>
            ))}
          </div>
          {period === "custom" && (
            <div className="custom-range">
              <div className="month-nav">
                <button type="button" onClick={() => setChipMonth(jalaliMonthStart(addDays(chipMonth, -1)))} disabled={!canPrev}>ماه قبل</button>
                <span>{monthName.format(chipMonth)}</span>
                <button type="button" onClick={() => setChipMonth(nextMonth)} disabled={!canNext}>ماه بعد</button>
              </div>
              <p className="hint">تا حدود چهارصد روز قبل. روزی که برای «تا روز» انتخاب می‌کنید داخل بازه است.</p>
              <span className="label">از روز</span>
              <div className="day-chips" role="listbox" aria-label="شروع بازه">
                {daysOfJalaliMonth(chipMonth).map((d) => (
                  <button type="button" key={`f-${d.toISOString()}`} role="option" aria-selected={midnight(customFrom).getTime() === d.getTime()}
                    className={midnight(customFrom).getTime() === d.getTime() ? "on" : ""} onClick={() => setCustomFrom(d)}>
                    {d.toDateString() === midnight(now).toDateString() ? "امروز" : dayChipLabel.format(d)}
                  </button>
                ))}
              </div>
              <span className="label">تا روز (پایان داخل بازه است)</span>
              <div className="day-chips" role="listbox" aria-label="پایان بازه">
                {daysOfJalaliMonth(chipMonth).map((d) => (
                  <button type="button" key={`t-${d.toISOString()}`} role="option" aria-selected={midnight(customTo).getTime() === d.getTime()}
                    className={midnight(customTo).getTime() === d.getTime() ? "on" : ""} onClick={() => setCustomTo(d)}>
                    {d.toDateString() === midnight(now).toDateString() ? "امروز" : dayChipLabel.format(d)}
                  </button>
                ))}
              </div>
            </div>
          )}
        </>
      )}
      <p className="muted small">{subtitle}</p>
      {screen.name === "hub" && <Hub from={from} to={to} onOpen={setScreen} onReceivables={onReceivables} />}
      {screen.name === "profit" && <ProfitDrill from={from} to={to} onOpenCase={onOpenCase} onPay={() => setScreen({ name: "pay" })} />}
      {screen.name === "work" && <WorkDrill from={from} to={to} onOpenCase={onOpenCase} onStaff={(id) => setScreen({ name: "staff", id })} />}
      {screen.name === "satisfaction" && <SatisfactionDrill from={from} to={to} onOpenCase={onOpenCase} />}
      {screen.name === "losses" && <LossesDrill from={from} to={to} onOpenCase={onOpenCase} />}
      {screen.name === "received" && <ReceivedDrill from={from} to={to} />}
      {screen.name === "deposits" && <DepositsDrill from={from} to={to} onOpenCase={onOpenCase} />}
      {screen.name === "sources" && <SourcesDrill from={from} to={to} />}
      {screen.name === "pay" && <StaffPayBlock from={from} to={to} canManage={canManageStaff} onOpenCase={onOpenCase} />}
      {screen.name === "staff" && <StaffDrill from={from} to={to} id={screen.id} onOpenCase={onOpenCase} onPay={() => setScreen({ name: "pay" })} />}
    </SubPage>
  );
}

function Hub({ from, to, onOpen, onReceivables }: {
  from: Date; to: Date; onOpen: (s: Screen) => void; onReceivables: () => void;
}) {
  const { data, error, busy, retry } = useReport<Overview>("/api/v1/reports/overview", from, to);
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && (
        <>
          <ReportGroup title="پول">
            <div className="report-stack">
              <button type="button" className="report-stat wide report-link" onClick={() => onOpen({ name: "profit" })}>
                <span className="muted small">سود تقریبی</span>
                <strong className="font-num">{data.profit ? toman(data.profit.approximateProfitRials) : "—"}</strong>
                <span className="muted small">
                  {data.profit
                    ? `فروش ${toman(data.profit.salesRials)} · هزینه‌ها ${toman(data.profit.costsRials)}`
                    : "سود و قیمت خرید برای شما فعال نیست"}
                  {" "}‹
                </span>
              </button>
            </div>
            <div className="settings-list">
              <MoneyRow label="دریافتی در این بازه" value={toman(data.receivedRials)} onClick={() => onOpen({ name: "received" })} />
              {data.profit && <MoneyRow label="بیعانه‌ها" value="" hint="پولی که پیش از تحویل گرفته شده" onClick={() => onOpen({ name: "deposits" })} />}
              <MoneyRow label="نسیه‌ها (الان)" value={toman(data.receivablesRials)} hint="طلب از مشتریان، جدا از سود این بازه" onClick={onReceivables} />
              <MoneyRow label="دستمزد همکاران" value="" hint="حقوق، پورسانت و پاداش" onClick={() => onOpen({ name: "pay" })} />
            </div>
          </ReportGroup>
          <ReportGroup title="کار کارگاه">
            <div className="report-stack">
              <button type="button" className="report-stat wide report-link" onClick={() => onOpen({ name: "work" })}>
                <span className="muted small">کار انجام‌شده</span>
                <strong className="font-num">{formatNumber(data.work.deliveredCount)} تحویل · {formatNumber(data.work.servicesCount)} خدمت</strong>
                <span className="muted small">{formatNumber(data.work.openCount)} پرونده هنوز باز ‹</span>
              </button>
            </div>
          </ReportGroup>
          <ReportGroup title="مشتریان">
            <div className="report-stack">
              <button type="button" className="report-stat wide report-link" onClick={() => onOpen({ name: "satisfaction" })}>
                <span className="muted small">رضایت مشتری</span>
                <strong className="font-num">
                  {data.satisfaction?.satisfiedPercent != null ? `${formatNumber(data.satisfaction.satisfiedPercent)}٪ راضی` : "—"}
                  {data.satisfaction?.average != null ? ` · ${scoreText(data.satisfaction.average)}` : ""}
                </strong>
                <span className="muted small">
                  {data.satisfaction ? `${formatNumber(data.satisfaction.lowUnanswered)} نظر پایین پیگیری‌نشده` : "نظرسنجی برای این کسب‌وکار روشن نیست"}
                  {" "}‹
                </span>
              </button>
            </div>
            <div className="settings-list">
              <MoneyRow label="راه آشنایی" value="" hint="مشتریان جدید و فروش هر راه" onClick={() => onOpen({ name: "sources" })} />
            </div>
          </ReportGroup>
          <ReportGroup title="خسارت و زیان">
            <div className="report-stack">
              <button type="button" className="report-stat wide report-link" onClick={() => onOpen({ name: "losses" })}>
                <span className="muted small">خسارت و زیان</span>
                <strong className="font-num">{toman(data.losses.totalRials)}</strong>
                <span className="muted small">{formatNumber(data.losses.customerDamageCount)} خسارت مشتری · {formatNumber(data.losses.shopLossCount)} زیان مغازه ‹</span>
              </button>
            </div>
          </ReportGroup>
        </>
      )}
    </LoadBox>
  );
}

function ReportGroup({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="report-group">
      <h2>{title}</h2>
      {children}
    </section>
  );
}

function DepositsDrill({ from, to, onOpenCase }: { from: Date; to: Date; onOpenCase: (id: string) => void }) {
  const { data, error, busy, retry } = useReport<{
    totalRials: number; items: { caseId: string; number: number; customer: string | null; amountRials: number; paidAt: string; delivered: boolean }[];
  }>("/api/v1/reports/deposits", from, to);
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && (
        <>
          <p className="report-hero font-num">{toman(data.totalRials)}</p>
          <p className="hint">پول‌هایی که در این بازه، پیش از تحویل وسیله دریافت شده‌اند.</p>
          {data.items.length === 0 ? <p className="muted small">در این بازه بیعانه‌ای ثبت نشده است.</p> : (
            <div className="settings-list">
              {data.items.map((x, i) => (
                <MoneyRow key={`${x.caseId}-${i}`} label={`${x.customer ?? "مشتری"} · ${caseCode(x.number)}`} value={toman(x.amountRials)}
                  hint={`${dayChipLabel.format(new Date(x.paidAt))} · ${x.delivered ? "تحویل شده" : "هنوز تحویل نشده"}`} onClick={() => onOpenCase(x.caseId)} />
              ))}
            </div>
          )}
        </>
      )}
    </LoadBox>
  );
}

function SourcesDrill({ from, to }: { from: Date; to: Date }) {
  const { data, error, busy, retry } = useReport<{ items: { source: string | null; customers: number; salesRials: number }[] }>(
    "/api/v1/reports/acquisition", from, to);
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && (
        <>
          <p className="hint">تعداد، مشتریان جدیدِ این بازه است؛ فروش، پرونده‌های تحویل‌شده در همین بازه.</p>
          {data.items.length === 0 ? <p className="muted small">در این بازه مشتری یا فروشی ثبت نشده است.</p> : (
            <div className="settings-list">
              {data.items.map((x) => (
                <MoneyRow key={x.source ?? "-"} label={x.source ?? "ثبت نشده"} value={`${formatNumber(x.customers)} مشتری`} hint={`فروش ${toman(x.salesRials)}`} />
              ))}
            </div>
          )}
        </>
      )}
    </LoadBox>
  );
}

function MoneyRow({ label, value, hint, onClick }: { label: string; value: string; hint?: string; onClick?: () => void }) {
  const inner = (
    <>
      <span className="settings-row-text"><span>{label}</span>{hint && <span className="muted small">{hint}</span>}</span>
      <strong className="font-num">{value}</strong>
      {onClick && <span className="muted" aria-hidden="true">‹</span>}
    </>
  );
  if (onClick) return <button type="button" className="settings-row" onClick={onClick}>{inner}</button>;
  return <div className="settings-row static">{inner}</div>;
}

function ProfitDrill({ from, to, onOpenCase, onPay }: { from: Date; to: Date; onOpenCase: (id: string) => void; onPay: () => void }) {
  const { data, error, busy, retry } = useReport<ProfitReport>("/api/v1/reports/profit", from, to, "pageSize=100");
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && (
        <>
          {data.approximateProfitRials != null && <p className="report-hero font-num">{toman(data.approximateProfitRials)}</p>}
          <p className="hint">{data.note}</p>
          {data.approximateProfitRials == null && <p className="hint">سود و قیمت خرید فقط برای مالک است. فروش و دستمزد را می‌بینید.</p>}
          <div className="settings-list">
            <MoneyRow label="فروش (تحویل‌شده‌ها)" value={toman(data.salesRials)} />
            <MoneyRow label="اجرت و خدمات" value={toman(data.laborAndServicesRials)} />
            <MoneyRow label="کالا" value={toman(data.partsSalesRials)} />
            {data.partsCostRials != null && <MoneyRow label="منهای خرید کالا" value={toman(data.partsCostRials)} />}
            {data.grossProfitRials != null && <MoneyRow label="سود ناخالص" value={toman(data.grossProfitRials)} />}
            <MoneyRow label="منهای دستمزد (قبل از کسور)" value={toman(data.staffPayRials)} hint="حقوق، پورسانت و پاداش" onClick={onPay} />
            <MoneyRow label="منهای زیان مغازه" value={toman(data.shopLossRials)} hint="زیانِ ساخته‌شده از قطعهٔ جبرانی دوباره کم نشده است" />
            {data.approximateProfitRials != null && <MoneyRow label="سود تقریبی" value={toman(data.approximateProfitRials)} />}
            <MoneyRow label="تخفیف داده‌شده" value={toman(data.discountRials)} />
          </div>
          {data.missingPurchasePriceCount != null && data.missingPurchasePriceCount > 0 && (
            <p className="hint" role="status">{formatNumber(data.missingPurchasePriceCount)} قلم قیمت خرید ندارند و هزینهٔ خریدشان در سود صفر حساب شده است.</p>
          )}
          <SectionHead title="پرونده‌ها، کم‌سودترین اول" />
          {data.cases.items.length === 0 ? (
            <p className="muted small">در این بازه فروشی ثبت نشده است. فروش با تاریخ تحویل اول حساب می‌شود.</p>
          ) : (
            <div className="settings-list">
              {data.cases.items.map((c) => (
                <button type="button" key={c.caseId} className="settings-row" onClick={() => onOpenCase(c.caseId)}>
                  <span className="settings-row-text">
                    <span>{c.customer ?? "مشتری"} · <span className="case-code" dir="ltr">{caseCode(c.number)}</span></span>
                    <span className="muted small">فروش {toman(c.salesRials)}{c.costRials != null ? ` · خرید ${toman(c.costRials)}` : ""}</span>
                  </span>
                  {c.profitRials != null && <strong className="font-num">{toman(c.profitRials)}</strong>}
                  <span className="muted" aria-hidden="true">‹</span>
                </button>
              ))}
            </div>
          )}
        </>
      )}
    </LoadBox>
  );
}

function WorkDrill({ from, to, onOpenCase, onStaff }: {
  from: Date; to: Date; onOpenCase: (id: string) => void; onStaff: (id: string) => void;
}) {
  const { data, error, busy, retry } = useReport<WorkReport>("/api/v1/reports/work", from, to);
  const [which, setWhich] = useState<"opened" | "delivered" | "open" | "returned" | "cancelled">("delivered");
  const lists = data && {
    opened: { label: "پذیرش", n: data.opened, rows: data.openedCases.items, empty: "در این بازه پذیرشی ثبت نشده است." },
    delivered: { label: "تحویل", n: data.delivered, rows: data.deliveredCases.items, empty: "در این بازه تحویلی ثبت نشده است. تاریخ، تحویل اول است." },
    open: { label: "هنوز باز", n: data.open, rows: data.openCases.items, empty: "پروندهٔ بازی نیست." },
    returned: { label: "برگشتی", n: data.returned, rows: data.returnedCases.items, empty: "در این بازه برگشتی ثبت نشده است." },
    cancelled: { label: "لغو", n: data.cancelled, rows: data.cancelledCases.items, empty: "در این بازه لغوی ثبت نشده است." },
  };
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && lists && (
        <>
          <div className="segmented wide" role="tablist" aria-label="نوع کار">
            {(Object.keys(lists) as (keyof typeof lists)[]).map((k) => (
              <button type="button" key={k} role="tab" aria-selected={which === k} className={which === k ? "on" : ""} onClick={() => setWhich(k)}>
                {lists[k].label} {formatNumber(lists[k].n)}
              </button>
            ))}
          </div>
          <CaseList rows={lists[which].rows} empty={lists[which].empty} onOpenCase={onOpenCase} />
          <SectionHead title="به تفکیک خدمت" />
          {data.byService.length === 0 ? <p className="muted small">در تحویل‌های این بازه خدمتی ثبت نشده است.</p> : (
            <div className="settings-list">
              {data.byService.map((s) => (
                <div key={s.title} className="settings-row static">
                  <span className="settings-row-text"><span>{s.title}</span><span className="muted small">{formatNumber(s.count)} بار</span></span>
                  <strong className="font-num">{toman(s.salesRials)}</strong>
                </div>
              ))}
            </div>
          )}
          <SectionHead title="به تفکیک همکار" />
          <p className="hint">کار تمام‌شده از روی مجری خدمت است، نه کسی که دکمهٔ مرحله را زده است.</p>
          {data.byStaff.length === 0 ? <p className="muted small">در این بازه کار تمام‌شده‌ای برای همکاری ثبت نشده است.</p> : (
            <div className="settings-list">
              {data.byStaff.map((p) => (
                <button type="button" key={p.membershipId} className="settings-row" onClick={() => onStaff(p.membershipId)}>
                  <span className="settings-row-text">
                    <span>{p.name}</span>
                    <span className="muted small">
                      {ROLE_NAMES[p.role] ?? p.role} · {formatNumber(p.completedServices)} خدمت
                      {p.averageScore != null ? ` · رضایت ${scoreText(p.averageScore)}` : ""}
                      {` · دستمزد ${toman(p.incomeRials)}`}
                    </span>
                  </span>
                  <span className="muted" aria-hidden="true">‹</span>
                </button>
              ))}
            </div>
          )}
          <SectionHead title="ایرادهای پرتکرار" />
          <h3>اعلام‌شده توسط مشتری</h3>
          {data.reportedProblems.length === 0 ? <p className="muted small">در این بازه ایرادی اعلام نشده است.</p> : (
            <div className="settings-list">
              {data.reportedProblems.map((x) => (
                <div key={x.title} className="settings-row static"><span>{x.title}</span><span className="font-num">{formatNumber(x.count)} بار</span></div>
              ))}
            </div>
          )}
          <h3>پیداشده در کارگاه</h3>
          {data.foundProblems.length === 0 ? <p className="muted small">در این بازه ایرادی در کارگاه ثبت نشده است.</p> : (
            <div className="settings-list">
              {data.foundProblems.map((x) => (
                <div key={x.title} className="settings-row static"><span>{x.title}</span><span className="font-num">{formatNumber(x.count)} بار</span></div>
              ))}
            </div>
          )}
        </>
      )}
    </LoadBox>
  );
}

function StaffDrill({ from, to, id, onOpenCase, onPay }: {
  from: Date; to: Date; id: string; onOpenCase: (id: string) => void; onPay: () => void;
}) {
  const { data, error, busy, retry } = useReport<WorkReport>("/api/v1/reports/work", from, to);
  const person = data?.byStaff.find((p) => p.membershipId === id) ?? null;
  const cases = data?.deliveredCases.items.filter((c) => person?.caseIds.includes(c.caseId)) ?? [];
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && !person && <p className="muted small">برای این همکار در این بازه کاری ثبت نشده است.</p>}
      {person && (
        <>
          <SectionHead title={person.name} action={<Badge tone="neutral">{ROLE_NAMES[person.role] ?? person.role}</Badge>} />
          <div className="settings-list">
            <MoneyRow label="خدمت تمام‌شده" value={formatNumber(person.completedServices)} hint={`${formatNumber(person.completedCases)} پرونده`} />
            <MoneyRow label="رضایت" value={person.averageScore != null ? scoreText(person.averageScore) : "—"} hint={person.surveyResponses ? `${formatNumber(person.surveyResponses)} نظر` : "نظری ثبت نشده"} />
            <MoneyRow label="دستمزد قبل از کسور" value={toman(person.incomeRials)} hint={`پورسانت ${toman(person.commissionRials)} · پاداش ${toman(person.bonusRials)}`} onClick={onPay} />
          </div>
          <SectionHead title="پرونده‌ها" />
          <CaseList rows={cases} empty="پروندهٔ تحویل‌شده‌ای برای این همکار در فهرست نیست." onOpenCase={onOpenCase} />
        </>
      )}
    </LoadBox>
  );
}

function SatisfactionDrill({ from, to, onOpenCase }: { from: Date; to: Date; onOpenCase: (id: string) => void }) {
  const { data, error, busy, retry } = useReport<SatisfactionReport>("/api/v1/reports/satisfaction", from, to);
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && !data.enabled && <p className="muted small">نظرسنجی برای این کسب‌وکار روشن نیست.</p>}
      {data && data.enabled && data.sent === 0 && <p className="muted small">در این بازه نظرسنجی‌ای فرستاده نشده است. نرخ پاسخ از همان پیامک‌های فرستاده‌شده در بازه حساب می‌شود.</p>}
      {data && data.enabled && data.sent > 0 && (
        <>
          <div className="report-grid">
            <div className="report-stat"><span className="muted small">مشتریان راضی</span><strong className="font-num">{data.satisfiedPercent != null ? `${formatNumber(data.satisfiedPercent)}٪` : "—"}</strong></div>
            <div className="report-stat"><span className="muted small">میانگین</span><strong className="font-num">{data.average != null ? scoreText(data.average) : "—"}</strong></div>
            <div className="report-stat wide">
              <span className="muted small">نرخ پاسخ</span>
              <strong className="font-num">{data.responseRatePercent != null ? `${formatNumber(data.responseRatePercent)}٪ از ${formatNumber(data.sent)} پیامک` : "—"}</strong>
              <span className="muted small">{formatNumber(data.responses)} پاسخ از همان‌هایی که در این بازه فرستاده شدند</span>
            </div>
          </div>
          {data.lowUnanswered > 0 && <p className="hint"><Badge tone="warn">{formatNumber(data.lowUnanswered)} نظر پایین پیگیری نشده</Badge></p>}
          <SectionHead title="توزیع امتیاز" />
          <div className="settings-list">
            {data.distribution.map((d) => (
              <div key={d.stars} className="settings-row static">
                <span>{formatNumber(d.stars)} ستاره</span>
                <strong className="font-num">{formatNumber(d.count)}</strong>
              </div>
            ))}
          </div>
          <SectionHead title="سؤال‌ها" />
          {data.questions.length === 0 ? <p className="muted small">هنوز پاسخی برای سؤال‌ها نیست.</p> : (
            <div className="settings-list">
              {data.questions.map((q) => (
                <div key={q.question} className="settings-row static">
                  <span className="settings-row-text"><span>{q.question}</span><span className="muted small">{formatNumber(q.responses)} پاسخ</span></span>
                  <span className="report-score"><StarRow rating={q.average} /><strong className="font-num">{scoreText(q.average)}</strong></span>
                </div>
              ))}
            </div>
          )}
          <SectionHead title="به تفکیک همکار" />
          <p className="hint">مسئول پرونده، انجام‌دهندهٔ اجرت، و مجری خدمت هر کدام این نظر را می‌گیرند.</p>
          {data.staff.length === 0 ? <p className="muted small">هنوز نظری به همکاری وصل نشده است.</p> : (
            <div className="settings-list">
              {data.staff.map((s) => (
                <div key={s.membershipId} className="settings-row static">
                  <span className="settings-row-text"><span>{s.name}</span><span className="muted small">{formatNumber(s.responses)} نظر</span></span>
                  {s.average != null && <strong className="font-num">{scoreText(s.average)}</strong>}
                </div>
              ))}
            </div>
          )}
          <SectionHead title="نظرهای پایین" />
          {data.low.length === 0 ? <p className="muted small">نظر پایینی در این بازه نیست.</p> : (
            <div className="settings-list">
              {data.low.map((l) => (
                <button type="button" key={l.id} className="settings-row" onClick={() => onOpenCase(l.id)}>
                  <span className="settings-row-text">
                    <span>{l.customer ?? "مشتری"}{l.score != null ? `، ${scoreText(l.score)}` : ""}</span>
                    {l.comment && <span className="muted small">«{l.comment}»</span>}
                    <span className="muted small">{l.followed ? "پیگیری شد" : "پیگیری نشده"} · <span className="case-code" dir="ltr">{caseCode(l.number)}</span></span>
                  </span>
                  {!l.followed && <Badge tone="warn">پیگیری نشده</Badge>}
                  <span className="muted" aria-hidden="true">‹</span>
                </button>
              ))}
            </div>
          )}
        </>
      )}
    </LoadBox>
  );
}

function LossesDrill({ from, to, onOpenCase }: { from: Date; to: Date; onOpenCase: (id: string) => void }) {
  const { data, error, busy, retry } = useReport<LossesReport>("/api/v1/reports/losses", from, to);
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && (
        <>
          <p className="hint">مبلغ تعهدشده به مشتری پولِ رفته نیست و با زیان مغازه جمع نمی‌شود.</p>
          <SectionHead title="خسارت به مشتری" action={<Badge>{formatNumber(data.customerDamages.count)}</Badge>} />
          {data.customerDamages.count === 0 ? <p className="muted small">در این بازه خسارتی ثبت نشده است.</p> : (
            <>
              <div className="settings-list">
                <MoneyRow label="تعهدشده" value={toman(data.customerDamages.pledgedRials)} />
                <MoneyRow label="جبران‌شده" value={toman(data.customerDamages.compensatedRials)} />
                <MoneyRow label="مانده" value={toman(data.customerDamages.remainingRials)} />
              </div>
              <div className="settings-list">
                {data.customerDamages.items.map((d) => (
                  <button type="button" key={d.id} className="settings-row" onClick={() => onOpenCase(d.caseId)}>
                    <span className="settings-row-text">
                      <span>{d.customer ?? "مشتری"} · <span className="case-code" dir="ltr">{caseCode(d.number)}</span></span>
                      <span className="muted small">مانده {toman(d.remainingRials)}</span>
                    </span>
                    <strong className="font-num">{toman(d.pledgedRials)}</strong>
                  </button>
                ))}
              </div>
            </>
          )}
          <SectionHead title="هزینهٔ واقعی جبران" />
          <p className="hint">خرید قطعه‌هایی که به جبران خسارت دادیم. این خرید در سود، داخل هزینهٔ کالا است و دوباره از زیان کم نمی‌شود.</p>
          {data.compensationCost.totalRials == null ? <p className="muted small">قیمت خرید فقط برای مالک است.</p> : data.compensationCost.items.length === 0 ? <p className="muted small">در این بازه قطعهٔ جبرانی‌ای مصرف نشده است.</p> : (
            <div className="settings-list">
              <MoneyRow label="جمع خرید" value={toman(data.compensationCost.totalRials)} />
              {data.compensationCost.items.map((i) => (
                <button type="button" key={i.id} className="settings-row" onClick={() => onOpenCase(i.caseId)}>
                  <span className="settings-row-text"><span>{i.title}</span><span className="muted small case-code" dir="ltr">{caseCode(i.number)}</span></span>
                  {i.costRials != null && <strong className="font-num">{toman(i.costRials)}</strong>}
                </button>
              ))}
            </div>
          )}
          <SectionHead title="زیان مغازه" action={<Badge>{formatNumber(data.shopLosses.items.filter((x) => !x.linkedToCompensation).length)}</Badge>} />
          <p className="hint">از سود همین بازه کم شده: {toman(data.shopLosses.countedInProfitRials)}. تاریخ زیان، تاریخ ثبت آن است.</p>
          {data.shopLosses.items.length === 0 ? <p className="muted small">در این بازه زیان مغازه‌ای ثبت نشده است.</p> : (
            <>
              {data.shopLosses.byResponsible.length > 0 && (
                <div className="settings-list">
                  {data.shopLosses.byResponsible.map((r) => (
                    <div key={r.responsibleMembershipId} className="settings-row static">
                      <span className="settings-row-text"><span>{r.responsibleName ?? "مسئول"}</span><span className="muted small">{formatNumber(r.count)} مورد</span></span>
                      <strong className="font-num">{toman(r.amountRials)}</strong>
                    </div>
                  ))}
                </div>
              )}
              <div className="settings-list">
                {data.shopLosses.items.map((l) => (
                  <button type="button" key={l.id} className="settings-row" onClick={() => l.caseId && onOpenCase(l.caseId)} disabled={!l.caseId}>
                    <span className="settings-row-text">
                      <span>{l.responsibleName ?? "مسئول"}{l.number != null ? <> · <span className="case-code" dir="ltr">{caseCode(l.number)}</span></> : ""}</span>
                      <span className="muted small">{l.linkedToCompensation ? "وصل به قطعهٔ جبرانی؛ در سود دوباره کم نشده" : (l.internalNote ?? "زیان مغازه")}</span>
                    </span>
                    <strong className="font-num">{toman(l.amountRials)}</strong>
                  </button>
                ))}
              </div>
            </>
          )}
          <SectionHead title="کار ضمانتی و برگشتی" />
          {data.warranty.returnedCount === 0 && data.warranty.bonuses.length === 0 ? <p className="muted small">در این بازه برگشت یا پرداخت ضمانتی نیست.</p> : (
            <>
              <div className="settings-list">
                <MoneyRow label="برگشتی" value={formatNumber(data.warranty.returnedCount)} />
                <MoneyRow label="پرداخت ضمانتی" value={toman(data.warranty.payRials)} hint="این مبلغ داخل دستمزد هم هست و جدا از سود کم نمی‌شود" />
              </div>
              {data.warranty.returns.length > 0 && (
                <div className="settings-list">
                  {data.warranty.returns.map((r) => (
                    <button type="button" key={r.caseId} className="settings-row" onClick={() => onOpenCase(r.caseId)}>
                      <span className="settings-row-text">
                        <span>{r.customer ?? "مشتری"} · <span className="case-code" dir="ltr">{caseCode(r.number)}</span></span>
                        {r.returnReason && <span className="muted small">{r.returnReason}</span>}
                      </span>
                      <span className="muted" aria-hidden="true">‹</span>
                    </button>
                  ))}
                </div>
              )}
            </>
          )}
        </>
      )}
    </LoadBox>
  );
}

function ReceivedDrill({ from, to }: { from: Date; to: Date }) {
  const { data, error, busy, retry } = useReport<Overview>("/api/v1/reports/overview", from, to);
  return (
    <LoadBox busy={busy} error={error} onRetry={retry}>
      {data && (
        <>
          <p className="report-hero font-num">{toman(data.receivedRials)}</p>
          <p className="hint">پول‌هایی که در این بازه روی پرونده‌های حذف‌نشده ثبت شده‌اند. نسیه و سود با این عدد عوض نمی‌شوند.</p>
        </>
      )}
    </LoadBox>
  );
}
