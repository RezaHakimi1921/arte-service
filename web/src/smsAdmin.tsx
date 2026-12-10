import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError, api, apiBlob } from "./api";
import { useFeedback } from "./feedback";
import { jalaliDate } from "./license";
import { BottomSheet, SheetOption } from "./sheet";
import { Field, NumberInput, formatNumber } from "./ui";
import { Skeleton } from "./design";

const errorText = (e: unknown) => (e instanceof ApiError ? e.message : "خطا در ارتباط با سرور");
const toman = (rials: number) => `${formatNumber(Math.round(rials / 10))} تومان`;

type Status = {
  centralParts: number; committedParts: number; headroomParts: number;
  purchasePricePerPartRial: number; salePricePerPartRial: number; profitPerPartRial: number; lowCentralParts: number;
  warnings: string[];
};
type LedgerRow = { id: string; kind: string; parts: number; centralAfter: number; amountRial: number | null; note: string | null; createdAt: string; tenantId: string | null };
type Report = {
  days: number; purchasePricePerPartRial: number; salePricePerPartRial: number; profitPerPartRial: number;
  branchParts: number; arteParts: number; branchMessages: number; arteMessages: number;
  byKey: { kind: string; messageKey: string | null; messages: number; parts: number; saleRial: number; costRial: number }[];
};
type TemplateRequest = {
  id: string; tenantId: string; tenantName: string; messageKey: string; title: string;
  proposedText: string; note: string | null; status: string; createdAt: string; reviewNote: string | null;
};
type Overview = {
  status: Status; branches: { id: string; name: string; balanceParts: number }[]; ledger: LedgerRow[];
  report?: Report; pendingTemplateRequests?: number; pendingChargeRequests?: number;
};
type ChargeRequest = {
  id: string; tenantId: string; tenantName: string; amountRial: number; parts: number;
  salePricePerPartRial: number; status: string; note: string | null; createdAt: string;
  reviewedAt: string | null; reviewNote: string | null;
};
type QueueSummary = { total: number; queued: number; sending: number; sent: number; failed: number; cancelled: number };
type QueueRow = {
  id: string; tenantId: string; tenantName: string; messageKey: string; mobileMasked: string;
  status: string; attempts: number; lastError: string | null; createdAt: string;
};
type CatalogPackage = { code: string; title: string; amountToman: number; isActive: boolean; sortOrder: number };
type SmsCatalog = { taxRateBp: number; packages: CatalogPackage[] };

const KIND_TITLES: Record<string, string> = {
  central_topup: "خرید شارژ از اسمارت", central_sync: "هم‌سان‌سازی با پنل اسمارت", credit: "شارژ شعبه",
  spend: "ارسال پیام", spend_arte: "ارسال پیام (هزینه‌ی آرته)", refund: "بازگشت پارت",
};
const WARNINGS: Record<string, string> = {
  central_exceeded: "مجموع شارژ شعبه‌ها از موجودی دفتر مرکزی بیشتر است. پنل اسمارت را شارژ کنید و موجودی را ثبت کنید.",
  central_low: "موجودی دفتر مرکزی کم است. پنل اسمارت را شارژ کنید.",
};

function Warnings({ status }: { status: Status }) {
  if (status.warnings.length === 0) return null;
  return (
    <div className="card" role="alert">
      {status.warnings.map((w) => <p key={w}><strong>⚠ هشدار:</strong> {WARNINGS[w] ?? w}</p>)}
    </div>
  );
}

/** One number or an amount: parts win when both are filled. */
function AmountFields({ parts, amount, onParts, onAmount, priceRial, partsLabel }: {
  parts: string; amount: string; onParts: (v: string) => void; onAmount: (v: string) => void; priceRial: number; partsLabel: string;
}) {
  const fromAmount = amount ? Math.floor((Number(amount) * 10) / priceRial) : 0;
  return (
    <>
      <Field label={partsLabel}><NumberInput value={parts} onChange={onParts} max={9} /></Field>
      <Field label="یا مبلغ پرداخت‌شده (تومان)"><NumberInput value={amount} onChange={onAmount} max={12} suffix="تومان" /></Field>
      {!parts && amount && <p className="muted small">معادل <strong className="font-num">{formatNumber(fromAmount)}</strong> پارت با قیمت {toman(priceRial)}.</p>}
    </>
  );
}

/** Central balance, prices, and every branch's credit. */
export function AdminSmsPage({ onBack, onOpen, onOpenLogs, openChargesOnMount }: {
  onBack: () => void; onOpen: (id: string) => void; onOpenLogs?: () => void; openChargesOnMount?: boolean;
}) {
  const { notify } = useFeedback();
  const [data, setData] = useState<Overview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [sheet, setSheet] = useState<null | "topup" | "sync" | "prices" | "catalog" | "requests" | "charges" | "queue">(null);
  const [catalog, setCatalog] = useState<SmsCatalog | null>(null);
  const [catalogTaxPercent, setCatalogTaxPercent] = useState("");
  const [catalogPackages, setCatalogPackages] = useState<CatalogPackage[]>([]);
  const [parts, setParts] = useState(""); const [amount, setAmount] = useState(""); const [note, setNote] = useState("");
  const [buy, setBuy] = useState(""); const [sell, setSell] = useState(""); const [low, setLow] = useState("");
  const [requests, setRequests] = useState<TemplateRequest[] | null>(null);
  const [review, setReview] = useState<TemplateRequest | null>(null);
  const [charges, setCharges] = useState<ChargeRequest[] | null>(null);
  const [chargeReview, setChargeReview] = useState<ChargeRequest | null>(null);
  const [chargeNote, setChargeNote] = useState("");
  const [queueSummary, setQueueSummary] = useState<QueueSummary | null>(null);
  const [queueRows, setQueueRows] = useState<QueueRow[] | null>(null);
  const [queueSelected, setQueueSelected] = useState<Record<string, boolean>>({});

  const load = useCallback(() => api<Overview>("/api/v1/admin/sms").then(setData).catch((e) => setError(errorText(e))), []);
  useEffect(() => { load(); }, [load]);
  useEffect(() => {
    if (openChargesOnMount && data) void openChargesSheet();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- run once when landing with ?openCharges
  }, [openChargesOnMount, data]);

  async function openRequests() {
    setSheet("requests");
    setRequests(null);
    try { setRequests(await api<TemplateRequest[]>("/api/v1/admin/sms/template-requests")); }
    catch (e) { notify(errorText(e), "error"); setSheet(null); }
  }

  async function openCatalog() {
    setSheet("catalog");
    setCatalog(null);
    try {
      const c = await api<SmsCatalog>("/api/v1/admin/sms/catalog");
      setCatalog(c);
      setCatalogTaxPercent(String(c.taxRateBp / 100));
      setCatalogPackages(c.packages.map((p) => ({ ...p })));
    } catch (e) { notify(errorText(e), "error"); setSheet(null); }
  }

  async function openCharges() { await openChargesSheet(); }

  async function openChargesSheet() {
    setSheet("charges");
    setCharges(null);
    setChargeReview(null);
    setChargeNote("");
    try { setCharges(await api<ChargeRequest[]>("/api/v1/admin/sms/charge-requests?status=pending")); }
    catch (e) { notify(errorText(e), "error"); setSheet(null); }
  }

  async function openChargeReceipt(id: string) {
    try {
      const blob = await apiBlob(`/api/v1/admin/sms/charge-requests/${id}/receipt`);
      const url = URL.createObjectURL(blob);
      window.open(url, "_blank", "noopener");
      setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } catch (e) { notify(errorText(e), "error"); }
  }

  async function openQueue() {
    setSheet("queue");
    setQueueSummary(null);
    setQueueRows(null);
    setQueueSelected({});
    try {
      const [sum, rows] = await Promise.all([
        api<QueueSummary>("/api/v1/admin/sms/queue/summary"),
        api<QueueRow[]>("/api/v1/admin/sms/queue?status=queued"),
      ]);
      setQueueSummary(sum);
      setQueueRows(rows);
    } catch (e) { notify(errorText(e), "error"); setSheet(null); }
  }

  async function run(work: () => Promise<unknown>, done: string) {
    setBusy(true);
    try { await work(); notify(done); setSheet(null); setParts(""); setAmount(""); setNote(""); setReview(null); await load(); }
    catch (e) { notify(errorText(e), "error"); }
    finally { setBusy(false); }
  }

  if (error) return <section className="admin"><button className="link back" onClick={onBack}>→ فهرست</button><p className="error" role="alert">{error}</p></section>;
  if (!data) return <Skeleton />;
  const s = data.status;
  const r = data.report;
  const body = { parts: parts ? Number(parts) : undefined, amountRial: amount ? Number(amount) * 10 : undefined, note: note || undefined };

  return (
    <section className="admin">
      <button className="link back" onClick={onBack}>→ فهرست</button>
      <h2>پیامک و شارژ</h2>
      <Warnings status={s} />

      {(data.pendingChargeRequests ?? 0) > 0 && (
        <button type="button" className="card admin-facts" onClick={() => void openCharges()} style={{ textAlign: "right", width: "100%" }}>
          <p><strong>⚠ {formatNumber(data.pendingChargeRequests!)} درخواست شارژ پیامک</strong> در انتظار تأیید است.</p>
          <span className="muted small">رسید را ببینید و تأیید یا رد کنید</span>
        </button>
      )}
      {(data.pendingTemplateRequests ?? 0) > 0 && (
        <button type="button" className="card admin-facts" onClick={() => void openRequests()} style={{ textAlign: "right", width: "100%" }}>
          <p><strong>⚠ {formatNumber(data.pendingTemplateRequests!)} درخواست تغییر متن پیامک</strong> در انتظار تأیید است.</p>
          <span className="muted small">برای بررسی و تأیید/رد بزنید</span>
        </button>
      )}
      <button type="button" className="block admin-menu-row" onClick={() => void openCatalog()}>تنظیمات پیامک (بسته و مالیات)</button>
      <button type="button" className="block admin-menu-row" onClick={() => void openCharges()}>
        درخواست‌های شارژ پیامک
        {(data.pendingChargeRequests ?? 0) > 0 && (
          <span className="admin-menu-badge font-num" aria-label={`${data.pendingChargeRequests} در انتظار`}>{formatNumber(data.pendingChargeRequests!)}</span>
        )}
      </button>
      <button type="button" className="block admin-menu-row" onClick={() => void openQueue()}>صف پیامک‌های معوق</button>
      {onOpenLogs && <button type="button" className="block admin-menu-row" onClick={onOpenLogs}>لاگ پیامک</button>}
      <button type="button" className="block admin-menu-row" onClick={() => void openRequests()}>
        درخواست‌های تغییر متن
        {(data.pendingTemplateRequests ?? 0) > 0 && (
          <span className="admin-menu-badge font-num" aria-label={`${data.pendingTemplateRequests} در انتظار`}>{formatNumber(data.pendingTemplateRequests!)}</span>
        )}
      </button>

      <div className="card admin-facts">
        <h3>شارژ دفتر مرکزی (پنل اسمارت)</h3>
        <p><span className="muted">موجودی:</span> <strong className="font-num">{formatNumber(s.centralParts)}</strong> پارت</p>
        <p><span className="muted">تعهد شعبه‌ها:</span> <span className="font-num">{formatNumber(s.committedParts)}</span> پارت · <span className="muted">آزاد برای تخصیص:</span> <strong className="font-num">{formatNumber(s.headroomParts)}</strong> پارت</p>
        <p className="muted small">خرید {toman(s.purchasePricePerPartRial)} · فروش {toman(s.salePricePerPartRial)} · سود هر پارت {toman(s.profitPerPartRial)}</p>
        <button className="primary block" onClick={() => setSheet("topup")}>ثبت خرید شارژ از اسمارت</button>
        <button className="block" onClick={() => setSheet("sync")}>ثبت موجودی پنل اسمارت</button>
        <button className="block" onClick={() => { setBuy(String(s.purchasePricePerPartRial / 10)); setSell(String(s.salePricePerPartRial / 10)); setLow(String(s.lowCentralParts)); setSheet("prices"); }}>قیمت‌ها</button>
      </div>

      {r && (
        <div className="card admin-facts">
          <h3>گزارش ۳۰ روز اخیر</h3>
          <p><span className="muted">پیام شعبه:</span> <strong className="font-num">{formatNumber(r.branchMessages)}</strong> · <span className="font-num">{formatNumber(r.branchParts)}</span> پارت · فروش {toman(r.branchParts * r.salePricePerPartRial)}</p>
          <p><span className="muted">پیام آرته (OTP و …):</span> <strong className="font-num">{formatNumber(r.arteMessages)}</strong> · <span className="font-num">{formatNumber(r.arteParts)}</span> پارت · هزینه {toman(r.arteParts * r.purchasePricePerPartRial)}</p>
          <p className="muted small">نرخ خرید {toman(r.purchasePricePerPartRial)} · فروش {toman(r.salePricePerPartRial)} · سود هر پارت {toman(r.profitPerPartRial)}</p>
          {r.byKey.length > 0 && (
            <div className="settings-list">
              {r.byKey.map((row) => (
                <div key={`${row.kind}-${row.messageKey}`} className="settings-row static">
                  <span className="settings-row-text">
                    <span>{row.messageKey ?? "—"} {row.kind === "spend_arte" ? "(آرته)" : ""}</span>
                    <span className="muted small">{formatNumber(row.messages)} پیام · {formatNumber(row.parts)} پارت</span>
                  </span>
                  <span className="font-num muted small">{toman(row.costRial)}</span>
                </div>
              ))}
            </div>
          )}
        </div>
      )}

      <h3>شارژ شعبه‌ها</h3>
      {data.branches.length === 0 && <p className="muted">هنوز به هیچ شعبه‌ای شارژ داده نشده. از صفحه‌ی هر کسب‌وکار، بخش «پیامک» را باز کنید.</p>}
      <div className="settings-list">
        {data.branches.map((b) => (
          <button key={b.id} type="button" className="settings-row admin-row" onClick={() => onOpen(b.id)}>
            <span className="settings-row-text"><strong>{b.name}</strong></span>
            <span className="font-num">{formatNumber(b.balanceParts)} پارت</span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
        ))}
      </div>

      <h3>آخرین تغییرات</h3>
      <div className="settings-list">
        {data.ledger.map((l) => (
          <div key={l.id} className="settings-row static">
            <span className="settings-row-text">
              <span>{KIND_TITLES[l.kind] ?? l.kind} <span className="muted small">· {jalaliDate.format(new Date(l.createdAt))}</span></span>
              {l.note && <span className="muted small">{l.note}</span>}
            </span>
            <span className="font-num" dir="ltr">{l.parts > 0 ? "+" : ""}{formatNumber(l.parts)}</span>
          </div>
        ))}
      </div>

      <BottomSheet open={sheet === "topup"} title="خرید شارژ از اسمارت" onClose={() => setSheet(null)}>
        <p className="muted small">بعد از شارژ پنل اسمارت، همان مقدار را اینجا ثبت کنید تا به موجودی مرکزی اضافه شود.</p>
        <AmountFields parts={parts} amount={amount} onParts={setParts} onAmount={setAmount} priceRial={s.purchasePricePerPartRial} partsLabel="تعداد پارت" />
        <Field label="یادداشت"><input value={note} onChange={(e) => setNote(e.target.value)} maxLength={300} /></Field>
        <SheetOption label={busy ? "در حال ثبت…" : "ثبت"} disabled={busy || (!parts && !amount)}
          onClick={() => run(() => api("/api/v1/admin/sms/central/topup", { body }), "شارژ مرکزی ثبت شد")} />
      </BottomSheet>

      <BottomSheet open={sheet === "sync"} title="موجودی پنل اسمارت" onClose={() => setSheet(null)}>
        <p className="muted small">موجودی مرکزی با عددی که در پنل اسمارت می‌بینید برابر می‌شود (تا وقتی اسمارت API موجودی ندهد، دستی).</p>
        <Field label="موجودی پنل (پارت)"><NumberInput value={parts} onChange={setParts} max={9} /></Field>
        <Field label="یادداشت"><input value={note} onChange={(e) => setNote(e.target.value)} maxLength={300} /></Field>
        <SheetOption label={busy ? "در حال ثبت…" : "ثبت موجودی"} disabled={busy || !parts}
          onClick={() => run(() => api("/api/v1/admin/sms/central/sync", { body: { parts: Number(parts), note: note || undefined } }), "موجودی مرکزی به‌روز شد")} />
      </BottomSheet>

      <BottomSheet open={sheet === "catalog"} title="تنظیمات پیامک" onClose={() => setSheet(null)}
        footer={catalog ? (
          <button type="button" className="primary block" disabled={busy || !catalogTaxPercent} aria-busy={busy}
            onClick={() => {
              const taxBp = Math.round(Number(catalogTaxPercent) * 100);
              void run(async () => {
                await api("/api/v1/admin/sms/catalog", {
                  method: "PATCH",
                  body: { taxRateBp: taxBp, packages: catalogPackages },
                });
              }, "تنظیمات پیامک ذخیره شد");
            }}>
            {busy ? "در حال ذخیره…" : "ذخیره تنظیمات"}
          </button>
        ) : undefined}>
        {!catalog ? <Skeleton /> : (
          <>
            <p className="muted small">بسته‌های فعال همین الان برای شارژ شعبه‌ها (رسید واریز) استفاده می‌شوند. بعداً درگاه روی همین بسته‌ها سوار می‌شود.</p>
            <Field label="نرخ مالیات (درصد)">
              <NumberInput value={catalogTaxPercent} onChange={setCatalogTaxPercent} max={4} suffix="٪" />
            </Field>
            <h3 className="section-title">بسته‌های شارژ</h3>
            <div className="sms-package-edit">
              {catalogPackages.map((p, i) => (
                <div key={p.code} className="card">
                  <p><strong>{p.title}</strong> <span className="muted small" dir="ltr">{p.code}</span></p>
                  <label className="muted small" style={{ display: "flex", alignItems: "center", gap: "0.35rem" }}>
                    <input type="checkbox" checked={p.isActive} onChange={(e) => {
                      const next = [...catalogPackages];
                      next[i] = { ...p, isActive: e.target.checked };
                      setCatalogPackages(next);
                    }} />
                    فعال برای شارژ
                  </label>
                  <Field label="مبلغ بسته (تومان)">
                    <NumberInput value={String(p.amountToman)} max={12}
                      onChange={(v) => {
                        const next = [...catalogPackages];
                        next[i] = { ...p, amountToman: Number(v) || 0 };
                        setCatalogPackages(next);
                      }} suffix="تومان" />
                  </Field>
                </div>
              ))}
            </div>
          </>
        )}
      </BottomSheet>

      <BottomSheet open={sheet === "prices"} title="قیمت هر پارت" onClose={() => setSheet(null)}>
        <Field label="قیمت خرید از اسمارت"><NumberInput value={buy} onChange={setBuy} max={9} suffix="تومان" /></Field>
        <Field label="قیمت فروش به شعبه"><NumberInput value={sell} onChange={setSell} max={9} suffix="تومان" /></Field>
        <Field label="هشدار وقتی موجودی مرکزی کمتر از (پارت)"><NumberInput value={low} onChange={setLow} max={9} /></Field>
        <SheetOption label={busy ? "در حال ذخیره…" : "ذخیره"} disabled={busy || !buy || !sell}
          onClick={() => run(() => api("/api/v1/admin/sms/prices", { method: "PUT", body: { purchasePricePerPartRial: Number(buy) * 10, salePricePerPartRial: Number(sell) * 10, lowCentralParts: low ? Number(low) : undefined } }), "قیمت‌ها ذخیره شد")} />
      </BottomSheet>

      <BottomSheet open={sheet === "requests" && !review} title="درخواست‌های تغییر متن" onClose={() => setSheet(null)}>
        {!requests && <Skeleton />}
        {requests && requests.length === 0 && <p className="muted">درخواست معلقی نیست.</p>}
        {requests?.map((req) => (
          <button key={req.id} type="button" className="settings-row" onClick={() => setReview(req)}>
            <span className="settings-row-text">
              <strong>{req.tenantName}</strong>
              <span className="muted small">{req.title} · {jalaliDate.format(new Date(req.createdAt))}</span>
            </span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
        ))}
      </BottomSheet>

      <BottomSheet open={!!review} title={review?.title ?? "بررسی متن"} onClose={() => setReview(null)}>
        {review && (
          <>
            <p className="muted small">{review.tenantName}</p>
            <p className="sms-preview">{review.proposedText}</p>
            {review.note && <p className="hint">توضیح شعبه: {review.note}</p>}
            <SheetOption label={busy ? "در حال تأیید…" : "تأیید و اعمال متن"} disabled={busy}
              onClick={() => run(() => api(`/api/v1/admin/sms/template-requests/${review.id}/approve`, { method: "POST" }), "متن تأیید شد",)} />
            <SheetOption label="رد درخواست" tone="danger" disabled={busy}
              onClick={() => run(() => api(`/api/v1/admin/sms/template-requests/${review.id}/reject`, { method: "POST", body: {} }), "درخواست رد شد")} />
          </>
        )}
      </BottomSheet>

      <BottomSheet open={sheet === "charges" && !chargeReview} title="درخواست‌های شارژ" onClose={() => setSheet(null)}>
        {!charges && <Skeleton />}
        {charges && charges.length === 0 && <p className="muted">درخواست شارژ معلقی نیست.</p>}
        {charges?.map((c) => (
          <button key={c.id} type="button" className="settings-row" onClick={() => { setChargeReview(c); setChargeNote(""); }}>
            <span className="settings-row-text">
              <strong>{c.tenantName}</strong>
              <span className="muted small font-num">{formatNumber(Math.round(c.amountRial / 10))} تومان · {formatNumber(c.parts)} پارت · {jalaliDate.format(new Date(c.createdAt))}</span>
            </span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
        ))}
      </BottomSheet>

      <BottomSheet open={!!chargeReview} title="بررسی شارژ" onClose={() => setChargeReview(null)}>
        {chargeReview && (
          <>
            <p className="muted small">{chargeReview.tenantName}</p>
            <p><strong className="font-num">{formatNumber(Math.round(chargeReview.amountRial / 10))}</strong> تومان · <strong className="font-num">{formatNumber(chargeReview.parts)}</strong> پارت</p>
            {chargeReview.note && <p className="hint">یادداشت شعبه: {chargeReview.note}</p>}
            <button type="button" className="block" onClick={() => void openChargeReceipt(chargeReview.id)}>مشاهده رسید</button>
            <Field label="یادداشت بررسی"><input value={chargeNote} onChange={(e) => setChargeNote(e.target.value)} maxLength={300} /></Field>
            <SheetOption label={busy ? "در حال تأیید…" : "تأیید و شارژ کیف"} disabled={busy}
              onClick={() => run(async () => {
                await api(`/api/v1/admin/sms/charge-requests/${chargeReview.id}/approve`, { method: "POST", body: { note: chargeNote || undefined } });
                setChargeReview(null);
                await openCharges();
              }, "شارژ تأیید شد")} />
            <SheetOption label="رد درخواست" tone="danger" disabled={busy}
              onClick={() => run(async () => {
                await api(`/api/v1/admin/sms/charge-requests/${chargeReview.id}/reject`, { method: "POST", body: { note: chargeNote || undefined } });
                setChargeReview(null);
                await openCharges();
              }, "درخواست رد شد")} />
          </>
        )}
      </BottomSheet>

      <BottomSheet open={sheet === "queue"} title="صف پیامک معوق" onClose={() => setSheet(null)}>
        {!queueSummary || !queueRows ? <Skeleton /> : (
          <>
            <p className="muted small">
              کل {formatNumber(queueSummary.total)} · صف {formatNumber(queueSummary.queued)} · ارسال‌شده {formatNumber(queueSummary.sent)} · ناموفق {formatNumber(queueSummary.failed)}
            </p>
            {queueRows.length === 0 && <p className="muted">پیام در صف نیست.</p>}
            <div className="settings-list">
              {queueRows.map((row) => (
                <label key={row.id} className="settings-row static">
                  <input type="checkbox" checked={!!queueSelected[row.id]}
                    onChange={(e) => setQueueSelected((s) => ({ ...s, [row.id]: e.target.checked }))} />
                  <span className="settings-row-text">
                    <strong>{row.tenantName}</strong>
                    <span className="muted small">{row.messageKey} · {row.mobileMasked} · {jalaliDate.format(new Date(row.createdAt))}</span>
                    {row.lastError && <span className="muted small">{row.lastError}</span>}
                  </span>
                </label>
              ))}
            </div>
            <SheetOption label={busy ? "در حال حذف…" : "لغو انتخاب‌شده‌ها"} tone="danger" disabled={busy || !Object.values(queueSelected).some(Boolean)}
              onClick={() => {
                const ids = Object.entries(queueSelected).filter(([, v]) => v).map(([id]) => id);
                if (!ids.length || !confirm(`لغو ${ids.length} پیام از صف؟`)) return;
                void run(async () => {
                  await api("/api/v1/admin/sms/queue/cancel", { method: "POST", body: { ids } });
                  await openQueue();
                }, "پیام‌های مجاز لغو شدند");
              }} />
          </>
        )}
      </BottomSheet>
    </section>
  );
}

type Template = {
  key: string; title: string; defaultText: string; draftText: string | null; approvedText: string | null;
  status: "default" | "draft" | "approved"; approvedAt: string | null; needsLink: boolean;
};
type Preview = { text: string; parts: number; length: number; error: string | null };
const STATUS_TEXT = { default: "متن سیستم", draft: "پیش‌نویس (تأیید نشده)", approved: "تأییدشده" } as const;

/** A branch's SMS credit and message texts, inside the business page. */
export function BranchSms({ id }: { id: string }) {
  const { notify } = useFeedback();
  const [wallet, setWallet] = useState<{ parts: number; status: Status; ledger: LedgerRow[] } | null>(null);
  const [tpl, setTpl] = useState<{ templates: Template[]; tags: { tag: string; title: string }[]; maxLength: number } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [credit, setCredit] = useState(false);
  const [parts, setParts] = useState(""); const [amount, setAmount] = useState(""); const [note, setNote] = useState("");
  const [edit, setEdit] = useState<Template | null>(null);
  const [text, setText] = useState("");
  const [preview, setPreview] = useState<Preview | null>(null);
  const area = useRef<HTMLTextAreaElement>(null);

  const load = useCallback(async () => {
    try {
      const [w, t] = await Promise.all([api<typeof wallet>(`/api/v1/admin/sms/businesses/${id}`), api<typeof tpl>(`/api/v1/admin/sms/businesses/${id}/templates`)]);
      setWallet(w); setTpl(t);
    } catch (e) { setError(errorText(e)); }
  }, [id]);
  useEffect(() => { load(); }, [load]);

  useEffect(() => {
    if (!edit) return;
    const h = window.setTimeout(() => {
      api<Preview>(`/api/v1/admin/sms/preview/${edit.key}`, { body: { text } }).then(setPreview).catch(() => setPreview(null));
    }, 300);
    return () => window.clearTimeout(h);
  }, [edit, text]);

  async function run(work: () => Promise<unknown>, done: string, after?: () => void) {
    setBusy(true);
    try { await work(); notify(done); after?.(); await load(); }
    catch (e) { notify(errorText(e), "error"); }
    finally { setBusy(false); }
  }

  const addTag = (tag: string) => {
    const el = area.current;
    const at = el?.selectionStart ?? text.length;
    setText(text.slice(0, at) + tag + text.slice(el?.selectionEnd ?? at));
  };

  if (error) return <p className="error" role="alert">{error}</p>;
  if (!wallet || !tpl) return <Skeleton />;
  const st = wallet.status;
  const give = (sign: 1 | -1) => run(
    () => api(`/api/v1/admin/sms/businesses/${id}/credit`, {
      body: { parts: parts ? sign * Number(parts) : undefined, amountRial: amount ? sign * Number(amount) * 10 : undefined, note: note || undefined },
    }), sign > 0 ? "شارژ شعبه ثبت شد" : "از شارژ شعبه کم شد", () => { setCredit(false); setParts(""); setAmount(""); setNote(""); });

  return (
    <>
      <h3>پیامک</h3>
      <div className="card admin-facts">
        <p><span className="muted">شارژ پیامک شعبه:</span> <strong className="font-num">{formatNumber(wallet.parts)}</strong> پارت</p>
        <p className="muted small">آزاد برای تخصیص از دفتر مرکزی: <span className="font-num">{formatNumber(st.headroomParts)}</span> پارت · قیمت فروش {toman(st.salePricePerPartRial)}</p>
        <Warnings status={st} />
        <button className="primary block" onClick={() => setCredit(true)}>شارژ دستی شعبه</button>
      </div>

      <h3>متن پیامک‌ها</h3>
      <p className="muted small">پیامک فقط با متن تأییدشده‌ی همین شعبه فرستاده می‌شود؛ بدون آن، متن سیستم استفاده می‌شود.</p>
      <div className="settings-list">
        {tpl.templates.map((t) => (
          <button key={t.key} type="button" className="settings-row admin-row" onClick={() => { setEdit(t); setText(t.draftText ?? t.approvedText ?? t.defaultText); setPreview(null); }}>
            <span className="settings-row-text">
              <strong>{t.title}</strong>
              <span className="muted small">{STATUS_TEXT[t.status]}{t.approvedAt && ` · ${jalaliDate.format(new Date(t.approvedAt))}`}</span>
            </span>
            <span className="muted" aria-hidden="true">‹</span>
          </button>
        ))}
      </div>

      <BottomSheet open={credit} title="شارژ دستی شعبه" onClose={() => setCredit(false)}>
        <AmountFields parts={parts} amount={amount} onParts={setParts} onAmount={setAmount} priceRial={st.salePricePerPartRial} partsLabel="تعداد پارت" />
        <Field label="یادداشت"><input value={note} onChange={(e) => setNote(e.target.value)} maxLength={300} /></Field>
        <SheetOption label={busy ? "در حال ثبت…" : "افزودن به شارژ شعبه"} disabled={busy || (!parts && !amount)} onClick={() => give(1)} />
        <SheetOption label="کم کردن از شارژ شعبه" tone="danger" disabled={busy || (!parts && !amount)} onClick={() => give(-1)} />
      </BottomSheet>

      <BottomSheet open={edit !== null} title={edit?.title ?? ""} onClose={() => setEdit(null)}>
        {edit && (
          <>
            <Field label="متن پیامک">
              <textarea ref={area} className="sms-text" value={text} maxLength={tpl.maxLength} onChange={(e) => setText(e.target.value)} />
            </Field>
            <div className="chips" role="group" aria-label="تگ‌ها">
              {tpl.tags.map((t) => <button type="button" key={t.tag} className="chip-button" title={t.title} onClick={() => addTag(t.tag)}>{t.tag}</button>)}
            </div>
            {preview && (
              <div className="card">
                <p className="muted small">پیش‌نمایش با نمونه — حدود <strong className="font-num">{formatNumber(preview.parts)}</strong> پارت · {formatNumber(preview.length)} نویسه</p>
                <p className="sms-preview">{preview.text}</p>
                {preview.error && <p className="error" role="alert">{preview.error}</p>}
              </div>
            )}
            <SheetOption label={busy ? "در حال ذخیره…" : "ذخیره‌ی پیش‌نویس"} disabled={busy || !!preview?.error}
              onClick={() => run(() => api(`/api/v1/admin/sms/businesses/${id}/templates/${edit.key}`, { method: "PUT", body: { text } }), "پیش‌نویس ذخیره شد")} />
            <SheetOption label={busy ? "در حال تأیید…" : "ذخیره و تأیید برای ارسال"} disabled={busy || !!preview?.error}
              onClick={() => run(async () => {
                await api(`/api/v1/admin/sms/businesses/${id}/templates/${edit.key}`, { method: "PUT", body: { text } });
                await api(`/api/v1/admin/sms/businesses/${id}/templates/${edit.key}/approve`, { method: "POST" });
              }, "متن تأیید شد", () => setEdit(null))} />
            <SheetOption label="بازگشت به متن سیستم" tone="danger" disabled={busy}
              onClick={() => run(() => api(`/api/v1/admin/sms/businesses/${id}/templates/${edit.key}/reset`, { method: "POST" }), "به متن سیستم برگشت", () => setEdit(null))} />
          </>
        )}
      </BottomSheet>
    </>
  );
}
