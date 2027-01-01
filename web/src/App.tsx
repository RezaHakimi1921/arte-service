import { useCallback, useEffect, useRef, useState } from "react";
import { api, ApiError, applySession, isServerDown, refresh, setSignedOutHandler, type Session } from "./api";
import { ServerUpgrading } from "./upgrading";
import { CaseDetail, CasesView, type CaseFilter } from "./cases";
import { FeedbackProvider } from "./feedback";
import { HomeView } from "./home";
import { NewCaseView } from "./intake";
import { QuickCaseView, intakeActionLabel } from "./quickIntake";
import { intakeButtons } from "./serviceCatalog";
import { ReportsPage } from "./reports";
import { BranchSmsSendLogPage } from "./smsSendLog";
import { hasDraft } from "./draft";
import { StaffDocumentsPage } from "./staffDocs";
import { SourceSettings } from "./intakeParts";
import { BranchesHome } from "./branches";
import { Intro } from "./mechanic";
import { NotificationBell } from "./survey";
import { SmsCreditAlarm } from "./smsQueue";
import { Tour, type TourStep } from "./tour";
import { AuthLayout, Login, SignupView, TrialWelcome, type FoundingWelcome, type SignupPayload } from "./login";
import { track } from "./siteEvents";
import { TrackPage } from "./track";
import { BranchBlocked, LicenseBanner, LicensePage, type LicenseStatus } from "./license";
import { AdminPanel } from "./admin";
import { useFeedback } from "./feedback";
import { setBusinessKinds } from "./vehicleForm";
import { VideoTrashPage, WorkshopListsPage, IntakeListsPage } from "./workshop";
import { FinancePage } from "./finance";
import { AccountPage, AppearancePage, BusinessPage, BusinessTypePage, ChecklistBindings, CustomerPage, IntakeRulesPage, ROLE_NAMES, ServicesProfilePage, SettingsHome, SmsCreditPage, StaffPage, SubPage, type SettingsPage } from "./settings";
import { CatalogView, ReceivablesView } from "./billing";
import { Customers, type CustomerProfileState } from "./customers";
import { Skeleton } from "./design";
import { startUsage, trackScreen } from "./usage";

type Me = {
  id: string;
  mobile: string;
  displayName: string | null;
  openMode: boolean;
  branchCount: number;
  isPlatformAdmin: boolean;
  business: {
    tenantId: string; name: string; role: string; permissions: string[]; requireAssigneeOnIntake: boolean;
    carChecklistEnabled?: boolean;
    checklistsEnabled?: boolean;
    tourDone: boolean; sampleCaseId: string | null; isActive: boolean; license: LicenseStatus; surveyEnabled: boolean; brand: string | null;
    support: boolean;
    businessType: string; vehicleKinds: string[];
    primaryIntake: string;
    offeredServiceKeys: string[] | null;
    serviceProfile: { configured: boolean; summary: string | null };
  } | null;
};
type Tab = "home" | "cases" | "customers" | "settings";


/** adminservice.artepersia.com (or ?admin in development) serves the platform admin panel instead of the shop app. */
const ADMIN_HOST = location.hostname.startsWith("adminservice.") || (import.meta.env.DEV && new URLSearchParams(location.search).has("admin"));

/** /t/{code}: the customer's tracking page, public and outside the app. */
/** «ورود به شعبه» from the admin panel (/?branch=<id>): read once at load, kept until a session uses it. */
const ENTER_BRANCH = (() => {
  const id = new URLSearchParams(location.search).get("branch");
  if (id) history.replaceState(null, "", location.pathname);
  return id && /^[0-9a-f-]{36}$/i.test(id) ? id : null;
})();

let entering: Promise<Session> | null = null;

const TRACK_MATCH = location.pathname.match(/^\/([ts])\/([a-z0-9]{6,16})\/?$/);
const TRACK_CODE = TRACK_MATCH?.[2] ?? null;
/** The survey SMS links to /s/{code}: the same customer page, opened at the survey. */
const TRACK_SURVEY = TRACK_MATCH?.[1] === "s";

export default function App() {
  if (TRACK_CODE) return <TrackPage code={TRACK_CODE} survey={TRACK_SURVEY} />;
  return ADMIN_HOST ? <AdminRoot /> : <><Intro /><ShopApp /></>;
}

/**
 * The admin site: its own sign-in (same accounts), no demo/open mode, and only platform admins get past the door.
 * Desktop gets a wide layout; on a phone it is the same panel as inside the app.
 */
function AdminRoot() {
  const [state, setState] = useState<"boot" | "login" | "denied" | "ok">("boot");
  const [me, setMe] = useState<Me | null>(null);
  useEffect(() => { setBusinessKinds(me?.business?.vehicleKinds ?? null); }, [me]);

  const signIn = useCallback(async (s: Session | null) => {
    applySession(s);
    if (!s) { setMe(null); setState("login"); return; }
    try {
      const m = await api<Me>("/api/v1/me");
      setMe(m);
      setState(m.isPlatformAdmin ? "ok" : "denied");
    } catch {
      setState("login");
    }
  }, []);

  useEffect(() => {
    document.title = "مدیریت آرته";
    setSignedOutHandler(() => { setMe(null); setState("login"); });
    refresh().then(signIn).catch(() => setState("login"));
  }, [signIn]);

  async function logout() {
    await api("/api/v1/auth/logout", { method: "POST" }).catch(() => {});
    signIn(null);
  }

  if (state === "boot") return <Skeleton />;
  if (state === "login") return <Login onDone={signIn} />;
  if (state === "denied")
    return (
      <main className="auth">
        <div className="card blocked">
          <h2>دسترسی ندارید</h2>
          <p>این بخش فقط برای مدیریت آرته است. با حساب مدیر وارد شوید.</p>
          <button onClick={logout}>خروج و ورود با حساب دیگر</button>
        </div>
      </main>
    );
  return (
    <FeedbackProvider>
      <div className="admin-app">
        <header className="admin-top">
          <strong>مدیریت آرته</strong>
          <span className="muted small">{me?.displayName ?? me?.mobile}</span>
          <a className="link small" href="https://service.artepersia.com">برنامه‌ی تعمیرگاه</a>
          <button className="link small" onClick={logout}>خروج</button>
        </header>
        <main className="admin-main">
          <AdminPanel />
        </main>
      </div>
    </FeedbackProvider>
  );
}

function ShopApp() {
  const [booting, setBooting] = useState(true);
  const [bootError, setBootError] = useState<string | null>(null);
  const [bootDown, setBootDown] = useState(false);
  const [session, setSession] = useState<Session | null>(null);
  const [me, setMe] = useState<Me | null>(null);

  // Anyone in more than one branch starts on «شعب شما»; picking a branch (or the top bar) leaves it.
  const [atBranches, setAtBranches] = useState(false);
  const signIn = useCallback(async (s: Session | null, picked = false) => {
    // «ورود به شعبه» from the admin panel: /?branch=<id> goes straight into that branch if I am a member there.
    const wanted = ENTER_BRANCH;
    if (s && wanted && !picked) {
      // Members, and the admin with support access (not in the list): the server decides.
      if (s.tenantId !== wanted) {
        try {
          // One request even if the app starts twice at once (development double start).
          entering ??= api<Session>("/api/v1/auth/select-tenant", { body: { tenantId: wanted } });
          s = await entering;
          picked = true;
        } catch { /* stays on the branches page */ }
      } else if (s.tenantId === wanted) picked = true;
    }
    applySession(s);
    setSession(s);
    setAtBranches(!!s && !picked && s.memberships.length > 1);
    setMe(s ? await api<Me>("/api/v1/me") : null);
  }, []);

  useEffect(() => {
    setSignedOutHandler(() => {
      setSession(null);
      setMe(null);
    });
    boot();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [signIn]);

  function boot() {
    setBooting(true);
    setBootError(null);
    setBootDown(false);
    refresh()
      .then(async (s) => s ?? (await openModeSession()))
      .then((s) => signIn(s))
      .catch((err) => {
        if (isServerDown(err)) setBootDown(true);
        else setBootError(err instanceof ApiError ? err.message : "خطا در ارتباط با سرور");
      })
      .finally(() => setBooting(false));
  }

  if (booting) return <Skeleton />;
  if (bootDown) return <ServerUpgrading onBack={boot} />;
  if (bootError)
    return (
      <main className="auth">
        <div className="card">
          <p>{bootError}</p>
          <button className="primary" onClick={boot}>تلاش دوباره</button>
        </div>
      </main>
    );
  if (!session || !me) return <Login onDone={signIn} />;
  if (atBranches || (!me.business && session.memberships.length > 1))
    return (
      <BranchesHome name={me.displayName ?? me.mobile} currentId={atBranches ? me.business?.tenantId : null}
        onPick={(s) => signIn(s, true)} onSignOut={() => signIn(null)}
        onClose={me.business && atBranches ? () => setAtBranches(false) : undefined} />
    );
  if (!me.business) return <ChooseBusiness session={session} onDone={signIn} />;
  // Platform support inside a shop must keep working even when the branch is switched off.
  if (!me.business.isActive && !me.business.support) return <BranchBlocked name={me.business.name} onSignOut={() => signIn(null)} />;
  return (
    <FeedbackProvider>
      <Shell me={me} onSignOut={() => signIn(null)} onBranches={() => setAtBranches(true)} onSettingsChanged={() => { api<Me>("/api/v1/me").then(setMe).catch(() => {}); }} />
    </FeedbackProvider>
  );
}

/** While sign-in is switched off on the server, everyone enters as the owner. Null when it is on. */
async function openModeSession(): Promise<Session | null> {
  try {
    return await api<Session>("/api/v1/auth/open", { method: "POST" });
  } catch {
    return null;
  }
}

/* ───────── Business ───────── */

/**
 * After the code is verified: a new number signs up (then sees the trial welcome); someone in several
 * businesses picks one, or registers another.
 */
function ChooseBusiness({ session, onDone }: { session: Session; onDone: (s: Session) => void }) {
  const [welcome, setWelcome] = useState<{ session: Session; freeCases: number; founding: FoundingWelcome | null } | null>(null);
  const adding = session.memberships.length === 0;

  const select = (tenantId: string) => api<Session>("/api/v1/auth/select-tenant", { body: { tenantId } });

  async function create(payload: SignupPayload) {
    const params = new URLSearchParams(location.search);
    const t = await api<{
      id: string; trialCaseLimit: number; founding?: boolean;
      foundingCapacity?: number | null; festivalFreeMonths?: number | null;
      festivalDiscountPercent?: number | null; foundingDiscountMonths?: number | null;
      festivalDiscountUntil?: string | null; festivalDiscountUnlimited?: boolean;
    }>("/api/v1/tenants", {
      body: {
        ownerName: payload.ownerName,
        name: payload.shopName || undefined,
        businessType: payload.businessType,
        otherActivityText: payload.otherActivityText,
        serviceKeys: payload.serviceKeys,
        acquisitionSource: payload.channel.acquisitionSource,
        acquisitionOther: payload.channel.acquisitionOther,
        utmSource: params.get("utm_source") || undefined,
        utmMedium: params.get("utm_medium") || undefined,
        utmCampaign: params.get("utm_campaign") || undefined,
        referrerHost: params.get("ref") || undefined,
      },
    });
    const founding = t.founding && t.foundingCapacity && t.festivalFreeMonths
      ? {
          capacity: t.foundingCapacity,
          freeMonths: t.festivalFreeMonths,
          discountPercent: t.festivalDiscountPercent ?? 0,
          discountMonths: t.festivalDiscountUnlimited ? null : t.foundingDiscountMonths ?? null,
          until: t.festivalDiscountUntil ?? null,
          unlimited: !!t.festivalDiscountUnlimited,
        }
      : null;
    track("signup_completed");
    setWelcome({ session: await select(t.id), freeCases: t.trialCaseLimit, founding });
    return t.trialCaseLimit;
  }

  if (welcome) return <TrialWelcome freeCases={welcome.freeCases} founding={welcome.founding} onContinue={() => onDone(welcome.session)} />;
  if (adding) return <SignupView onCreate={create} />;
  return (
    <AuthLayout>
      <div className="lg-heading">
        <span className="lg-overline">انتخاب کسب‌وکار</span>
        <h2>با کدام تعمیرگاه وارد می‌شوید؟</h2>
      </div>
      <div className="settings-list">
        {session.memberships.map((m) => (
          <button key={m.tenantId} className="settings-row" onClick={async () => onDone(await select(m.tenantId))}>
            <span className="settings-row-text"><span>{m.tenantName}</span><span className="muted small">{ROLE_NAMES[m.role] ?? m.role}</span></span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
        ))}
      </div>
    </AuthLayout>
  );
}

/* ───────── Shell ───────── */

function Shell({ me, onSignOut, onSettingsChanged, onBranches }: { me: Me; onSignOut: () => void; onSettingsChanged: () => void; onBranches: () => void }) {
  const [tab, setTab] = useState<Tab>("home");
  // A tapped push notification opens the app on that case (/?case=…).
  const [caseId, setCaseId] = useState<string | null>(() => {
    const c = new URLSearchParams(location.search).get("case");
    return c && /^[0-9a-f-]{36}$/i.test(c) ? c : null;
  });
  // Opened from a notification: the case page scrolls to the customer's feedback.
  const [surveyCase, setSurveyCase] = useState<string | null>(null);
  const [newCase, setNewCase] = useState(false);
  const [newCaseMode, setNewCaseMode] = useState<"full" | "quick">("full");
  const [intakeSeed, setIntakeSeed] = useState<string | null>(null);
  const [caseFilter, setCaseFilter] = useState<CaseFilter>({});
  const [undoCase, setUndoCase] = useState<{ id: string; number: number } | null>(null);
  const [morePage, setMorePage] = useState<SettingsPage | null>(null);
  const [customerProfile, setCustomerProfile] = useState<CustomerProfileState | null>(null);
  const can = (p: string) => me.business!.permissions.includes(p);
  const canIntake = (can("cases.create") || can("cases.intake")) && (me.openMode || me.business!.license.state !== "expired");
  const { notify } = useFeedback();
  // Businesses from before the tour have no sample yet: it is created first, then the tour opens.
  const needsSample = !me.business!.tourDone && can("cases.create") && !me.business!.sampleCaseId;
  const [touring, setTouring] = useState(!me.business!.tourDone && !needsSample);
  const [sampleId, setSampleId] = useState<string | null>(me.business!.sampleCaseId);
  const [homeKey, setHomeKey] = useState(0);

  async function startTour() {
    if (can("cases.create") && !sampleId) {
      try {
        const created = await api<{ caseId: string | null }>("/api/v1/onboarding/sample", { method: "POST" });
        // null: tenant has no allowed vehicle kinds (experimental-only) — tour continues without a sample case.
        if (created.caseId) setSampleId(created.caseId);
      } catch (err) {
        notify(err instanceof ApiError ? err.message : "پرونده‌ی نمونه ساخته نشد", "error");
        return;
      }
    }
    go("home");
    setTouring(true);
  }

  // Ref guard: React's development double-run must not create two samples.
  const sampleRequested = useRef(false);
  useEffect(() => {
    if (needsSample && !sampleRequested.current) {
      sampleRequested.current = true;
      void startTour();
    }
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  async function removeSample() {
    try {
      await api("/api/v1/onboarding/sample", { method: "DELETE" });
      setSampleId(null);
      setHomeKey((k) => k + 1);
      notify("داده‌های نمونه حذف شد");
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "حذف نشد", "error");
    }
  }

  async function finishTour(remove: boolean) {
    setTouring(false);
    go("home");
    api("/api/v1/onboarding/tour-done", { method: "POST" }).catch(() => {});
    if (remove) await removeSample();
  }

  function openSample() {
    setTab("cases");
    setNewCase(false);
    setMorePage(null);
    setCaseId(sampleId);
  }

  // Owners and managers walk through the sample case; technicians get the short version.
  const tourSteps: TourStep[] = can("cases.create") && sampleId ? [
    { title: "صف کار امروز", target: "queue", go: () => go("home"),
      body: "هر بار که برنامه را باز می‌کنید، این‌جا می‌بینید چه کاری مانده: پرونده‌های باز، کارهای متوقف، آماده‌ی تحویل و بی‌مسئول. روی هر خانه بزنید تا فهرستش باز شود." },
    { title: "پذیرش جدید", target: "new-case", go: () => go("home"),
      body: "وسیله که رسید، از این‌جا ثبتش کنید: شماره‌ی مشتری، نوع و مدل وسیله و ایراد. کمتر از یک دقیقه طول می‌کشد و بقیه را بعداً هم می‌شود کامل کرد." },
    { title: "پرونده‌ی نمونه", target: "case-head", go: openSample,
      body: "برای آشنایی یک پرونده‌ی نمونه ساخته‌ایم. مشتری و تماس، وسیله و پلاک، مرحله‌ی فعلی، مسئول و قول تحویل همه بالای صفحه‌اند." },
    { title: "قدم بعدی", target: "next-action", go: openSample,
      body: "دکمه‌ی بزرگ همیشه کار بعدی پرونده است. کارهای دیگر مثل «کار متوقف است» یا یادداشت، در دکمه‌های کوچک‌تر زیر آن هستند." },
    { title: "کالا، اجرت و پرداخت", target: "billing", go: openSample,
      body: "هر کالا و اجرتی که ثبت شود در صورت‌حساب می‌آید. قیمت خرید فقط برای شما دیده می‌شود و سود پرونده را حساب می‌کند. بیعانه و پرداخت‌ها هم همین‌جا ثبت می‌شوند." },
    { title: "عکس کار", target: "photos", go: openSample,
      body: "از وسیله و کار انجام‌شده عکس بگیرید؛ دوربین گوشی مستقیم باز می‌شود و عکس با مرحله‌ی کار در پرونده می‌ماند." },
    { title: "تاریخچه", target: "timeline", go: openSample,
      body: "هر تغییری با نام انجام‌دهنده و ساعتش ثبت می‌شود؛ هیچ اتفاقی در پرونده گم نمی‌شود." },
    { title: "همکاران و تنظیمات", target: "staff", go: () => go("settings"),
      body: "همکاران، نقش و دستمزدشان این‌جا تعریف می‌شود. فهرست قیمت، قوانین پذیرش، گزارش‌ها و نسیه‌ها هم در همین صفحه‌اند و این راهنما را هم از همین‌جا دوباره می‌بینید." },
    { title: "آماده‌اید", go: () => go("home"),
      body: "پرونده‌ی نمونه فقط برای آشنایی است. همین حالا حذفش کنید، یا بعداً از تنظیمات ← «حذف داده‌های نمونه»." },
  ] : [
    { title: "کارهای شما", target: "queue", go: () => go("home"),
      body: "این‌جا می‌بینید چه کارهایی به شما سپرده شده و کدام منتظر یا آماده‌ی تحویل است." },
    { title: "پرونده‌ها", target: "nav",
      body: "پرونده‌هایتان در «پرونده‌ها» هستند. داخل هر پرونده، دکمه‌ی بزرگ قدم بعدی کار است و از کار انجام‌شده عکس می‌گیرید." },
    { title: "آماده‌اید", body: "هر وقت خواستید، این راهنما از تنظیمات ← «راهنمای برنامه» دوباره باز می‌شود." },
  ];

  // A new page starts at the top, not at the previous page's scroll position.
  useEffect(() => { window.scrollTo(0, 0); }, [tab, caseId, newCase, newCaseMode, morePage]);

  const screen = tab === "cases" && newCase ? (newCaseMode === "quick" ? "quick_intake" : "intake")
    : (tab === "cases" || tab === "customers") && caseId ? "case"
    : tab === "settings" && morePage ? `settings_${morePage.toLowerCase()}`
    : tab;
  useEffect(() => { startUsage(); }, []);
  useEffect(() => { trackScreen(screen); }, [screen]);

  function go(next: Tab) {
    setTab(next);
    setCaseId(null);
    setSurveyCase(null);
    setNewCase(false);
    setMorePage(null);
    if (next !== "customers") setCustomerProfile(null);
  }
  function openCases(filter: CaseFilter) {
    setCaseFilter(filter);
    go("cases");
  }
  const intakeChoice = intakeButtons(me.business!.primaryIntake, me.business!.offeredServiceKeys);
  function startIntake(mode: "full" | "quick", mobile?: string | null) {
    setIntakeSeed(mobile ?? null);
    setNewCaseMode(mode);
    setTab("cases");
    setCaseId(null);
    setSurveyCase(null);
    setMorePage(null);
    setNewCase(true);
  }
  async function restoreCase() {
    if (!undoCase) return;
    await api(`/api/v1/cases/${undoCase.id}/restore`, { method: "POST" }).catch(() => {});
    setCaseId(undoCase.id);
    setUndoCase(null);
  }

  const navItems: { id: Tab; label: string; icon: string; go: () => void }[] = [
    { id: "home", label: "خانه", icon: "M3 11l9-8 9 8v10a1 1 0 0 1-1 1h-5v-7H9v7H4a1 1 0 0 1-1-1z", go: () => go("home") },
    { id: "cases", label: "پرونده‌ها", icon: "M9 3h6l1 2h3a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1h3zM8 11h8M8 15h5", go: () => { setCaseFilter({}); go("cases"); } },
    ...((can("cases.create") || can("cases.view_all"))
      ? [{ id: "customers" as Tab, label: "مشتریان", icon: "M16 19v-1a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v1M9 10a4 4 0 1 0 0-8 4 4 0 0 0 0 8zm13 9v-1a4 4 0 0 0-3-3.9M16 2.1a4 4 0 0 1 0 7.8", go: () => go("customers") }]
      : []),
    { id: "settings", label: "تنظیمات", icon: "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z", go: () => go("settings") },
  ];
  // Home and the case list use the full width on a desktop; forms and the case page stay narrow and readable.
  const wide = (tab === "home" && !caseId && !newCase) || (tab === "cases" && !caseId && !newCase) || (tab === "customers" && !caseId);

  let page;
  if (tab === "cases" && newCase && newCaseMode === "quick")
    page = <QuickCaseView canAssign={can("cases.assign")} canPay={can("payments.record")} vehicleKinds={me.business!.vehicleKinds} offeredServiceKeys={me.business!.offeredServiceKeys} selfName={me.displayName} selfMobile={me.mobile} onCreated={(id) => { setNewCase(false); setCaseId(id); }} onCancel={() => setNewCase(false)} onOpenFull={(mobile) => { setIntakeSeed(mobile.length === 11 ? mobile : null); setNewCaseMode("full"); }}
      onOpenStaff={() => { go("settings"); if (can("staff.manage")) setMorePage("staff"); }} />;
  else if (tab === "cases" && newCase)
    page = <NewCaseView draftScope={`${me.id}:${me.business!.tenantId}`} canAssign={can("cases.assign")} requireAssignee={me.business!.requireAssigneeOnIntake} vehicleKinds={me.business!.vehicleKinds} offeredServiceKeys={me.business!.offeredServiceKeys} carChecklistEnabled={!!me.business!.carChecklistEnabled} checklistsEnabled={me.business!.checklistsEnabled !== false} seedMobile={intakeSeed} onCreated={(id) => { setNewCase(false); setCaseId(id); }} onCancel={() => setNewCase(false)}
      onOpenStaff={() => { go("settings"); if (can("staff.manage")) setMorePage("staff"); }} />;
  else if (tab === "cases" && caseId)
    page = <CaseDetail key={caseId} id={caseId} offeredServiceKeys={me.business!.offeredServiceKeys} license={me.business!.license}
      onBuyAddon={can("settings.manage") ? () => { go("settings"); setMorePage("license"); } : undefined}
      focusSurvey={surveyCase === caseId} onBack={() => { setCaseId(null); setSurveyCase(null); }} onDeleted={(number) => { setUndoCase({ id: caseId, number }); setCaseId(null); }} />;
  else if (tab === "cases")
    page = <CasesView key={JSON.stringify(caseFilter)} initialFilter={caseFilter} onOpen={setCaseId} intake={intakeChoice} onStartIntake={startIntake} canCreate={canIntake}
      draft={hasDraft(`${me.id}:${me.business!.tenantId}`)} onDraft={() => startIntake("full")} />;
  else if (tab === "customers" && caseId)
    page = <CaseDetail key={caseId} id={caseId} offeredServiceKeys={me.business!.offeredServiceKeys} license={me.business!.license}
      onBuyAddon={can("settings.manage") ? () => { go("settings"); setMorePage("license"); } : undefined} focusSurvey={false}
      onBack={() => setCaseId(null)}
      onDeleted={(number) => { setUndoCase({ id: caseId, number }); setCaseId(null); }} />;
  else if (tab === "customers")
    page = <Customers canEdit={can("cases.create")} newCaseLabel={intakeActionLabel(intakeChoice.primary, !intakeChoice.secondary)} onNewCase={canIntake ? (mobile) => startIntake(intakeChoice.primary, mobile) : undefined}
      profile={customerProfile} onProfileChange={setCustomerProfile} onOpenCase={setCaseId} />;
  else if (tab === "settings") {
    const back = () => setMorePage(null);
    if (morePage === "receivables") page = <ReceivablesView onBack={() => setMorePage("reports")} onOpenCase={(id) => { setTab("cases"); setCaseId(id); }} />;
    else if (morePage === "catalog") page = <CatalogView onBack={back} canSeeCost={me.business!.role === "owner" || (me.business!.role === "supervisor" && can("reports.profit"))} />;
    else if (morePage === "account") page = <AccountPage onBack={back} />;
    else if (morePage === "business") page = <BusinessPage onBack={back} onSaved={onSettingsChanged} />;
    else if (morePage === "businessType") page = <BusinessTypePage onBack={back} onSaved={onSettingsChanged} />;
    else if (morePage === "services") page = <ServicesProfilePage onBack={back} onSaved={onSettingsChanged} />;
    else if (morePage === "intake") page = <IntakeRulesPage onBack={back} onSaved={onSettingsChanged} />;
    else if (morePage === "finance") page = <FinancePage onBack={back} />;
    else if (morePage === "workshop") page = <WorkshopListsPage onBack={back} onSaved={onSettingsChanged} bindings={<ChecklistBindings />} />;
    else if (morePage === "intakeLists") page = <IntakeListsPage onBack={back} />;
    else if (morePage === "videotrash") page = <VideoTrashPage onBack={back} />;
    else if (morePage === "smsCredit") page = (
      <SmsCreditPage
        onBack={back}
        canCharge={can("settings.manage")}
        canManageQueue={me.business!.role === "owner" || me.business!.role === "supervisor"}
      />
    );
    else if (morePage === "customer") page = <CustomerPage onBack={back} onSaved={onSettingsChanged} />;
    else if (morePage === "staffDocs") page = <StaffDocumentsPage onBack={back} canWrite={false} />;
    else if (morePage === "sources") page = <SubPage title="راه‌های آشنایی مشتری" onBack={back}><SourceSettings /></SubPage>;
    else if (morePage === "staff") page = <StaffPage onBack={back} canEditDocs={me.business!.role === "owner"} surveyEnabled={me.business!.surveyEnabled} offeredServiceKeys={me.business!.offeredServiceKeys} />;
    else if (morePage === "reports") page = <ReportsPage onBack={back} onReceivables={() => setMorePage("receivables")}
      canManageStaff={can("staff.manage")}
      onOpenCase={(id) => { setTab("cases"); setMorePage(null); setCaseId(id); setSurveyCase(id); }} />;
    else if (morePage === "smsLogs") page = (
      <BranchSmsSendLogPage
        onBack={back}
        onOpenCase={(id) => { setTab("cases"); setMorePage(null); setCaseId(id); }}
      />
    );
    else if (morePage === "license") page = <LicensePage onBack={back} />;
    else if (morePage === "admin" && me.isPlatformAdmin) page = <AdminPanel onBack={back} />;
    else if (morePage === "appearance") page = <AppearancePage onBack={back} applyTheme={applyTheme} />;
    else page = <SettingsHome name={me.displayName ?? me.mobile} mobile={me.mobile} role={me.business!.role} can={can}
      serviceProfileSub={me.business!.serviceProfile?.summary ?? undefined}
      serviceProfileConfigured={me.business!.serviceProfile?.configured ?? false}
      onOpen={setMorePage} onSignOut={onSignOut} openMode={me.openMode}
      onTour={startTour} onRemoveSample={sampleId && can("cases.create") ? removeSample : undefined}
      isPlatformAdmin={me.isPlatformAdmin} licenseText={licenseLine(me.business!.license)} />;
  }
  else page = <HomeView key={`${caseId}-${homeKey}`} name={me.displayName ?? null}
    license={!me.openMode && can("settings.manage") ? { status: me.business!.license, open: () => { go("settings"); setMorePage("license"); } } : null}
    canReports={can("reports.view")} onOpen={(id) => { setTab("cases"); setCaseId(id); }}
    onOpenSurvey={(id) => { setTab("cases"); setCaseId(id); setSurveyCase(id); }} surveyEnabled={me.business!.surveyEnabled}
    brand={me.branchCount > 1 ? { name: me.business!.brand, count: me.branchCount, open: onBranches } : null} onOpenCases={openCases} intake={intakeChoice} onStartIntake={startIntake} draft={hasDraft(`${me.id}:${me.business!.tenantId}`)} canCreate={canIntake}
    draftScope={`${me.id}:${me.business!.tenantId}`} onDraftDiscarded={() => setHomeKey((k) => k + 1)} />;

  return (
    <div className={`shell app2${wide ? " wide-page" : ""}`}>
      {/* Desktop: the menu stays on the side; phones keep the bottom bar. */}
      <aside className="sidebar" aria-label="بخش‌ها">
        <button type="button" className="sidebar-brand" onClick={me.branchCount > 1 ? onBranches : undefined} disabled={me.branchCount <= 1}>
          <ArteMark />
          <span><strong>آرته سرویس</strong><span>{me.business!.name}{me.branchCount > 1 ? " ▾" : ""}</span></span>
        </button>
        <nav>
          {navItems.map((n) => (
            <button key={n.id} type="button" className={tab === n.id ? "active" : ""} aria-current={tab === n.id ? "page" : undefined} onClick={n.go}>
              <svg viewBox="0 0 24 24" aria-hidden="true"><path d={n.icon} /></svg>
              <span>{n.label}</span>
            </button>
          ))}
        </nav>
        <button type="button" className="sidebar-user" onClick={() => { go("settings"); setMorePage("account"); }}>
          <span className="avatar" aria-hidden="true">{initials(me.displayName ?? me.mobile)}</span>
          <span><strong>{me.displayName ?? me.mobile}</strong><span>{ROLE_NAMES[me.business!.role] ?? me.business!.role}</span></span>
          <span aria-hidden="true">‹</span>
        </button>
      </aside>

      <div className="main-area">
        {me.openMode && (
          <div className="open-banner" role="status">
            این نسخه‌ی نمایشی آرته سرویس است و هر بازدیدکننده‌ای آن را می‌بیند؛ اطلاعات واقعی وارد نکنید.
          </div>
        )}
        <header className="topbar">
          <button type="button" className="btn-hamburger" onClick={onBranches} aria-label="منوی شعبه‌ها">
            <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
              <path d="M4 6h16M4 12h16M4 18h16" />
            </svg>
          </button>
          <div className="mobile-brand" style={{ flex: 1, minWidth: 0 }}>
            <ArteMark />
            <span><strong>{me.business!.name}</strong><span>{me.displayName ?? me.mobile}</span></span>
          </div>
          <div className="topbar-actions">
            <SmsCreditAlarm
              role={me.business!.role}
              canCharge={can("settings.manage")}
              onOpenCharge={() => { go("settings"); setMorePage("smsCredit"); }}
            />
            {me.business!.surveyEnabled && (
              <NotificationBell onOpenCase={(id) => { setTab("cases"); setNewCase(false); setMorePage(null); setCaseId(id); setSurveyCase(id); }} />
            )}
          </div>
        </header>
        {me.business!.support && (
          <div className="support-banner" role="status">
            حالت پشتیبانی آرته: با دسترسی کامل وارد این شعبه شده‌اید و هر تغییر به نام شما ثبت می‌شود.
          </div>
        )}
        {!me.openMode && (
          <LicenseBanner status={me.business!.license}
            onOpen={can("settings.manage") ? () => { go("settings"); setMorePage("license"); } : undefined} />
        )}
        <main className="content">
          {undoCase && tab === "cases" && !caseId && (
            <div className="toast" role="status">
              <span>پرونده <span dir="ltr">CASE-{undoCase.number}</span> حذف شد.</span>
              <button className="link" onClick={restoreCase}>بازگردانی</button>
            </div>
          )}
          {page}
        </main>
      </div>
      {touring && <Tour steps={tourSteps} canRemoveSample={!!sampleId && can("cases.create")} onFinish={finishTour} />}
      <nav className="bottom-nav" aria-label="بخش‌ها" data-tour="nav">
        {navItems.map((n) => <NavButton key={n.id} active={tab === n.id} onClick={n.go} label={n.label} icon={n.icon} />)}
      </nav>
    </div>
  );
}

/** The Arte «A» with the orange swoosh, as in the app icon. */
function ArteMark() {
  return (
    <span className="arte-mark" aria-hidden="true">
      <svg viewBox="102 121 26 30"><path d="M115 124 106 147h4.6l2-5.2h5.6l2 5.2h4.6L115 124Zm-1.3 13.5 1.3-3.6 1.3 3.6Z" fill="currentColor" /><path d="M104.5 148.5c4-3.5 10-5.5 21-6.5" fill="none" stroke="#e07b2c" strokeWidth="1.9" strokeLinecap="round" /></svg>
    </span>
  );
}

const initials = (name: string) => name.trim().split(/\s+/).slice(0, 2).map((w) => w[0]).join("‌");

function NavButton({ active, onClick, label, icon }: { active: boolean; onClick: () => void; label: string; icon: string }) {
  return (
    <button className={`nav-item${active ? " active" : ""}`} onClick={onClick} aria-current={active ? "page" : undefined}>
      <span className="nav-icon-wrap">
        <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true"><path d={icon} /></svg>
      </span>
      <span>{label}</span>
    </button>
  );
}


/** Applies a theme; persists it only when the user chose it (startup must not turn the default into a choice). */
export function applyTheme(theme: string, persist = true) {
  document.documentElement.dataset.theme = theme;
  document.querySelector('meta[name="theme-color"]')?.setAttribute("content", theme === "light" ? "#f3f5f8" : "#0f1115");
  if (!persist) return;
  try {
    localStorage.setItem("arte-theme", theme);
  } catch {
    /* storage may be blocked */
  }
}


function licenseLine(s: LicenseStatus) {
  if (s.state === "expired") return "تمام شده";
  if (s.onCaseTrial || (s.kind === "trial" && s.freeCasesLimit != null)) {
    return `دوره‌ی رایگان · ${new Intl.NumberFormat("fa-IR").format(s.freeCasesLeft ?? 0)} پرونده مانده`;
  }
  return `${s.kind === "trial" ? "دوره‌ی رایگان" : "فعال"} · ${new Intl.NumberFormat("fa-IR").format(s.daysLeft)} روز مانده`;
}
