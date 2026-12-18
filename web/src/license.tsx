import { useEffect, useRef, useState, type FormEvent } from "react";
import { ApiError, api } from "./api";
import { SubPage } from "./settings";
import { formatNumber } from "./ui";
import { Skeleton } from "./design";
import { PricingBoard, type ComparisonRow, type PricingPackage } from "./pricing";
import { BottomSheet, SheetOption } from "./sheet";
import { compress, COMPRESS_RECEIPT } from "./photos";

export type LicenseStatus = {
  state: "active" | "expiring" | "expired";
  daysLeft: number;
  endsAt: string | null;
  kind: string | null;
  freeCasesUsed?: number;
  freeCasesLimit?: number;
  freeCasesLeft?: number;
  onCaseTrial?: boolean;
  features?: string[];
  mediaUnlimited?: boolean;
  photoCasesUsed?: number;
  photoCasesLimit?: number;
  videoCasesUsed?: number;
  videoCasesLimit?: number;
  founding?: boolean;
  foundingEndsAt?: string | null;
  foundingFreeMonths?: number | null;
  foundingDiscountPercent?: number | null;
  foundingDiscountUntil?: string | null;
  foundingDiscountUnlimited?: boolean;
  foundingExcludedProductCodes?: string[] | null;
};

/** Paid/gift without the media add-on: uploads stay visible, new ones ask to buy the add-on. */
export function mediaAddonLocked(s: LicenseStatus) {
  if (s.state === "expired" || s.mediaUnlimited || s.onCaseTrial || s.kind === "trial") return false;
  if ((s.features ?? []).includes("media_survey")) return false;
  return s.kind === "paid" || s.kind === "gift";
}

export function MediaLockNote({ text, onBuy }: { text: string; onBuy?: () => void }) {
  return (
    <div className="card" role="status">
      <p>{text}</p>
      {onBuy && <button type="button" className="secondary" onClick={onBuy}>خرید افزونه</button>}
    </div>
  );
}
type LicenseView = {
  status: LicenseStatus;
  packages: PricingPackage[];
  comparison: ComparisonRow[];
  supportPhone: string | null;
  history: { id: string; kind: string; startsAt: string; endsAt: string; plan: string | null }[];
};

export const jalaliDate = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long", year: "numeric" });
export const KIND_NAMES: Record<string, string> = { trial: "دوره‌ی رایگان", paid: "اشتراک خریداری‌شده", gift: "هدیه‌ی آرته" };

/** Plain words for the state; colour only backs them up. */
export function licenseHeadline(s: LicenseStatus) {
  if (s.founding && s.state !== "expired") return `${formatNumber(s.foundingFreeMonths ?? 0)} ماه رایگان`;
  if (s.state === "expired") {
    return s.onCaseTrial || s.kind === "trial" ? "پرونده‌های رایگان تمام شد" : "اشتراک تمام شده است";
  }
  if (s.onCaseTrial || s.kind === "trial") {
    return s.state === "expiring" ? "پرونده‌های رایگان رو به پایان است" : "دوره‌ی رایگان (پرونده)";
  }
  return s.state === "expiring" ? "اشتراک رو به پایان است" : "اشتراک فعال";
}

function remainingLine(s: LicenseStatus) {
  if (s.founding && s.foundingEndsAt && s.state !== "expired") {
    return (
      <p className="license-days">
        <strong className="font-num">{formatNumber(s.foundingFreeMonths ?? 0)} ماه رایگان</strong>
        <span className="muted"> · تا {jalaliDate.format(new Date(s.foundingEndsAt))}</span>
      </p>
    );
  }
  if (s.onCaseTrial || (s.kind === "trial" && s.freeCasesLimit != null)) {
    const left = s.freeCasesLeft ?? Math.max(0, (s.freeCasesLimit ?? 15) - (s.freeCasesUsed ?? 0));
    const limit = s.freeCasesLimit ?? 15;
    const used = s.freeCasesUsed ?? limit - left;
    return (
      <p className="license-days">
        <strong className="font-num">{formatNumber(left)}</strong> از {formatNumber(limit)} پرونده رایگان مانده
        <span className="muted"> · {formatNumber(used)} استفاده‌شده</span>
      </p>
    );
  }
  return (
    <p className="license-days">
      <strong className="font-num">{formatNumber(s.daysLeft)}</strong> روز مانده
      {s.endsAt && <span className="muted"> · تا {jalaliDate.format(new Date(s.endsAt))}</span>}
    </p>
  );
}

type PaymentInfo = { supportPhone: string | null; cardNumber: string; cardHolderName: string };
type LicenseOrderRow = {
  id: string; kind: string; packageName: string; finalPriceRials: number; status: string;
  createdAt: string; rejectReason: string | null;
  preFestivalPriceRials?: number | null; festivalDiscountRials?: number | null;
};

function festivalPrice(s: LicenseStatus, catalogRials: number, productKey?: string) {
  const percent = s.foundingDiscountPercent ?? 0;
  if (percent < 1 || catalogRials < 1) return null;
  if (!s.foundingDiscountUnlimited) {
    if (!s.foundingDiscountUntil) return null;
    if (new Date(s.foundingDiscountUntil).getTime() <= Date.now()) return null;
  }
  const blocked = s.foundingExcludedProductCodes ?? [];
  const codes = (productKey ?? "").split("+").filter(Boolean);
  if (codes.some((c) => blocked.includes(c))) return null;
  const cut = Math.round(catalogRials * percent / 100);
  if (cut <= 0) return null;
  return { before: catalogRials, after: Math.max(0, catalogRials - cut), percent };
}
const ORDER_STATUS: Record<string, string> = {
  pending: "در انتظار بررسی", approved: "تأیید شد", rejected: "رد شد", cancelled: "لغو شد",
};

/** Settings → اشتراک: status, public-style pricing board, receipt purchase, history. */
export function LicensePage({ onBack }: { onBack: () => void }) {
  const [data, setData] = useState<LicenseView | null>(null);
  const [pay, setPay] = useState<PaymentInfo | null>(null);
  const [orders, setOrders] = useState<LicenseOrderRow[]>([]);
  const [addon, setAddon] = useState<{ available: boolean; finalPriceRials: number; preFestivalPriceRials?: number | null } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [months, setMonths] = useState(12);
  const [picked, setPicked] = useState<PricingPackage | null>(null);
  const [buyingAddon, setBuyingAddon] = useState(false);
  const [file, setFile] = useState<File | null>(null);
  const [draft, setDraft] = useState<{ file: File; url: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  function reloadOrders() {
    api<LicenseOrderRow[]>("/api/v1/license/orders").then(setOrders).catch(() => setOrders([]));
  }

  useEffect(() => {
    api<LicenseView>("/api/v1/license").then((d) => {
      setData(d);
      const preferred = new URLSearchParams(location.search).get("package")
        ?? sessionStorage.getItem("arte-pricing-package");
      if (preferred) {
        sessionStorage.removeItem("arte-pricing-package");
        const pkg = d.packages.find((p) => p.id === preferred);
        if (pkg) { setMonths(pkg.months); setPicked(pkg); }
      }
    }).catch((e) => setError(e instanceof ApiError ? e.message : "خطا"));
    api<PaymentInfo>("/api/v1/license/payment-info").then(setPay).catch(() => setPay(null));
    api<{ available: boolean; finalPriceRials: number; preFestivalPriceRials?: number | null }>("/api/v1/license/addon-quote").then(setAddon).catch(() => setAddon(null));
    reloadOrders();
  }, []);

  useEffect(() => () => {
    if (draft?.url) URL.revokeObjectURL(draft.url);
  }, [draft?.url]);

  const buyOpen = !!picked || buyingAddon;

  function closeBuy() {
    if (busy) return;
    setPicked(null);
    setBuyingAddon(false);
    setFile(null);
    setError(null);
    if (draft?.url) URL.revokeObjectURL(draft.url);
    setDraft(null);
  }

  function pickReceipt(files: FileList | null) {
    const next = files?.[0];
    if (!next) return;
    if (draft?.url) URL.revokeObjectURL(draft.url);
    setDraft({ file: next, url: URL.createObjectURL(next) });
  }

  function cancelDraft() {
    if (draft?.url) URL.revokeObjectURL(draft.url);
    setDraft(null);
  }

  function confirmDraft() {
    if (!draft) return;
    setFile(draft.file);
    cancelDraft();
  }

  async function submitOrder(e: FormEvent) {
    e.preventDefault();
    if (!file) { setError("عکس رسید را انتخاب کنید."); return; }
    const form = new FormData();
    try {
      const blob = await compress(file, COMPRESS_RECEIPT);
      form.append("file", blob, file.name || "receipt.jpg");
    } catch {
      form.append("file", file, file.name || "receipt.jpg");
    }
    if (buyingAddon) form.append("kind", "addon_upgrade");
    else if (picked) {
      form.append("kind", "purchase");
      form.append("packageId", picked.id);
    } else {
      setError("یک پلن را انتخاب کنید.");
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await api("/api/v1/license/orders", { body: form });
      setDone(buyingAddon ? "درخواست افزونه ثبت شد و پس از بررسی فعال می‌شود." : "درخواست خرید ثبت شد و پس از بررسی فعال می‌شود.");
      setFile(null);
      setPicked(null);
      setBuyingAddon(false);
      reloadOrders();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "ثبت سفارش انجام نشد");
    } finally {
      setBusy(false);
    }
  }

  const amount = buyingAddon ? addon?.finalPriceRials : picked?.finalPriceRials;
  const offer = !buyingAddon && data && picked ? festivalPrice(data.status, picked.finalPriceRials, picked.productKey) : null;
  const payRials = offer ? offer.after : amount;
  const phone = pay?.supportPhone || data?.supportPhone;

  return (
    <SubPage title="اشتراک" onBack={onBack}>
      {error && !buyOpen && <p className="error" role="alert">{error}</p>}
      {!data && !error && <Skeleton />}
      {data && (
        <>
          <div className={`card license-status ${data.status.state}`}>
            <span className="license-badge">{licenseHeadline(data.status)}</span>
            {data.status.state === "expired" ? (
              <p>
                پرونده‌های فعلی را می‌توانید ادامه دهید، تحویل بدهید و پرداخت ثبت کنید؛
                اما پذیرش جدید، عکس/فیلم جدید و پیامک تا تمدید بسته است.
              </p>
            ) : (
              remainingLine(data.status)
            )}
          </div>

          <h3>پلن‌ها و قیمت</h3>
          <PricingBoard
            packages={data.packages}
            comparison={data.comparison}
            months={months}
            onMonths={setMonths}
            hideFree={
              !data.status.onCaseTrial
              && (data.status.kind === "paid" || data.status.kind === "gift")
            }
            comparisonCollapsed
            cta={(pkg, column) => {
              if (column === "free") {
                return { label: "شروع کنید", onClick: () => { setPicked(null); setBuyingAddon(false); } };
              }
              if (!pkg) {
                return {
                  label: data.supportPhone ? "تماس برای قیمت" : "به‌زودی",
                  href: data.supportPhone ? `tel:${data.supportPhone}` : undefined,
                  onClick: data.supportPhone ? undefined : () => {},
                };
              }
              return {
                label: "خرید اشتراک",
                onClick: () => {
                  setDone(null);
                  setError(null);
                  setFile(null);
                  setBuyingAddon(false);
                  setPicked(pkg);
                },
              };
            }}
          />

          {addon?.available && (
            <div className="card">
              <p>افزونهٔ رسانه و نظرسنجی برای روزهای ماندهٔ اشتراک فعلی: <strong className="font-num">{formatNumber(Math.round(addon.finalPriceRials / 10))}</strong> تومان.</p>
              <button type="button" className="secondary" onClick={() => {
                setDone(null); setError(null); setFile(null); setPicked(null); setBuyingAddon(true);
              }}>خرید افزونه</button>
            </div>
          )}

          {done && <p className="card" role="status">{done}</p>}

          {orders.length > 0 && (
            <>
              <h3>سفارش‌های اشتراک</h3>
              <div className="settings-list">
                {orders.map((o) => (
                  <div key={o.id} className="settings-row static">
                    <span className="settings-row-text">
                      <span>{o.packageName}</span>
                      <span className="muted small">
                        {ORDER_STATUS[o.status] ?? o.status} · {formatNumber(Math.round(o.finalPriceRials / 10))} تومان
                        {(o.festivalDiscountRials ?? 0) > 0 && o.preFestivalPriceRials != null && (
                          <> · قبل از تخفیف {formatNumber(Math.round(o.preFestivalPriceRials / 10))} تومان</>
                        )}
                      </span>
                      {o.rejectReason && <span className="muted small">{o.rejectReason}</span>}
                    </span>
                  </div>
                ))}
              </div>
            </>
          )}

          {data.history.length > 0 && (
            <>
              <h3>سابقه</h3>
              <div className="settings-list">
                {data.history.map((h) => (
                  <div key={h.id} className="settings-row static">
                    <span className="settings-row-text">
                      <span>{h.plan ?? KIND_NAMES[h.kind] ?? h.kind}</span>
                      <span className="muted small">{jalaliDate.format(new Date(h.startsAt))} تا {jalaliDate.format(new Date(h.endsAt))}</span>
                    </span>
                  </div>
                ))}
              </div>
            </>
          )}
        </>
      )}

      <BottomSheet open={buyOpen} title={buyingAddon ? "خرید افزونه" : "خرید اشتراک"} onClose={closeBuy}>
        <form className="renew-how stack" onSubmit={(e) => { void submitOrder(e); }} noValidate>
          {error && <p className="error" role="alert">{error}</p>}
          {buyingAddon ? (
            <p>رسید افزونهٔ رسانه و نظرسنجی را بفرستید. مبلغ همان لحظهٔ ثبت است و تاریخ پایان اشتراک عوض نمی‌شود.</p>
          ) : picked ? (
            <p>
              پکیج «{picked.name}» — {offer ? (
                <>
                  <s className="font-num">{formatNumber(Math.round(offer.before / 10))}</s>{" "}
                  <strong className="font-num">{formatNumber(Math.round(offer.after / 10))}</strong> تومان
                  {" "}({formatNumber(offer.percent)}٪ تخفیف جشنواره).
                </>
              ) : (
                <><strong className="font-num">{formatNumber(Math.round(picked.finalPriceRials / 10))}</strong> تومان.</>
              )}
              {data?.status.foundingEndsAt && new Date(data.status.foundingEndsAt).getTime() > Date.now()
                ? ` بعد از تأیید، از پایان هدیه‌ی جشنواره (${jalaliDate.format(new Date(data.status.foundingEndsAt))}) اضافه می‌شود.`
                : data?.status.endsAt
                  ? ` بعد از تأیید، از پایان اشتراک فعلی (${jalaliDate.format(new Date(data.status.endsAt))}) اضافه می‌شود.`
                  : " بعد از تأیید از امروز فعال می‌شود."}
            </p>
          ) : null}
          {pay && (pay.cardNumber || pay.cardHolderName) && (
            <p>
              کارت: <span dir="ltr" className="font-num">{pay.cardNumber}</span>
              {pay.cardHolderName && <> به نام {pay.cardHolderName}</>}
            </p>
          )}
          {payRials != null && payRials > 0 && (
            <p>مبلغ قابل پرداخت: <strong className="font-num">{formatNumber(Math.round(payRials / 10))}</strong> تومان
              {buyingAddon && addon?.preFestivalPriceRials != null && addon.preFestivalPriceRials > (addon.finalPriceRials ?? 0) && (
                <> · قبل از تخفیف {formatNumber(Math.round(addon.preFestivalPriceRials / 10))} تومان</>
              )}
            </p>
          )}
          <input ref={fileRef} type="file" accept="image/jpeg,image/png,image/webp,image/*" hidden
            onChange={(e) => { pickReceipt(e.target.files); e.target.value = ""; }} />
          <button type="button" className="secondary block" onClick={() => fileRef.current?.click()}>
            {file ? "تغییر عکس رسید" : "انتخاب عکس رسید"}
          </button>
          {file && <p className="muted small">{file.name}</p>}
          <button type="submit" className="primary block" disabled={busy || !file} aria-busy={busy}>
            {busy ? "در حال ثبت سفارش…" : "ثبت رسید"}
          </button>
          {phone && (
            <a className="button secondary block" href={`tel:${phone}`}>
              تماس با پشتیبانی · <span dir="ltr" className="font-num">{phone}</span>
            </a>
          )}
        </form>
      </BottomSheet>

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
    </SubPage>
  );
}

/** Thin bar under the top bar: only when the subscription ends within 3 days or has ended. */
export function LicenseBanner({ status, onOpen }: { status: LicenseStatus; onOpen?: () => void }) {
  if (status.state === "active") return null;
  const text = status.state === "expired"
    ? (status.onCaseTrial || status.kind === "trial"
      ? "پرونده‌های رایگان تمام شد؛ پذیرش و پیامک جدید تا خرید اشتراک بسته است."
      : "اشتراک تمام شده؛ پرونده‌های فعلی باز است ولی پذیرش جدید تا تمدید بسته است.")
    : status.onCaseTrial || status.kind === "trial"
      ? `${formatNumber(status.freeCasesLeft ?? status.daysLeft)} پرونده رایگان مانده است.`
      : `${formatNumber(status.daysLeft)} روز تا پایان ${status.kind === "trial" ? "دوره‌ی رایگان" : "اشتراک"} مانده است.`;
  return (
    <div className={`license-banner ${status.state}`} role="status">
      <span>{text}</span>
      {onOpen && <button className="link" onClick={onOpen}>تمدید</button>}
    </div>
  );
}

/** Home screen, for managers: how long the subscription still runs (the banner takes over in the last days). */
export function LicenseStrip({ status, onOpen }: { status: LicenseStatus; onOpen: () => void }) {
  if (status.state !== "active") return null;
  const trialCases = status.onCaseTrial || (status.kind === "trial" && status.freeCasesLimit != null);
  return (
    <button type="button" className="license-strip" onClick={onOpen}>
      <span>{status.kind === "trial" ? "دوره‌ی رایگان" : "اشتراک"}</span>
      {trialCases ? (
        <strong className="font-num">{formatNumber(status.freeCasesLeft ?? 0)} پرونده مانده</strong>
      ) : (
        <strong className="font-num">{formatNumber(status.daysLeft)} روز مانده</strong>
      )}
      {!trialCases && status.endsAt && <span className="muted small">تا {jalaliDate.format(new Date(status.endsAt))}</span>}
      <span className="muted" aria-hidden="true">‹</span>
    </button>
  );
}

/** A branch the platform admin switched off: nothing works, so say so plainly and offer the way out. */
export function BranchBlocked({ name, onSignOut }: { name: string; onSignOut: () => void }) {
  async function signOut() {
    await api("/api/v1/auth/logout", { method: "POST" }).catch(() => {});
    onSignOut();
  }
  return (
    <main className="auth">
      <div className="card blocked">
        <h2>{name} غیرفعال است</h2>
        <p>دسترسی به این شعبه فعلاً بسته شده و اطلاعات آن محفوظ است. برای فعال‌سازی دوباره با پشتیبانی آرته تماس بگیرید.</p>
        <button onClick={signOut}>خروج از حساب</button>
      </div>
    </main>
  );
}
