import { Fragment, useCallback, useEffect, useState, type FormEvent } from "react";
import { api, apiBlob, ApiError } from "./api";
import { useFeedback } from "./feedback";
import { BottomSheet, SelectField, SelectSheet, SheetOption } from "./sheet";
import { Skeleton } from "./design";
import { compress, COMPRESS_RECEIPT } from "./photos";
import { Field, NumberInput, formatNumber, toLatinDigits } from "./ui";
import { CustomerReceipts } from "./finance";

/* ───────── types ───────── */

export type Item = {
  id: string; kind: string; title: string; quantity: number; unitPriceRials: number; unitCostRials: number | null;
  discountRials: number; supplier: string; status: string; performedBy: string | null; performedByName: string | null;
  warrantyDays: number | null; lineTotalRials: number; profitRials: number | null;
  caseServiceId?: string | null;
  customerDamageId?: string | null; compensationExcessMode?: string | null; compensationCreditRials?: number;
  /** True while the line is only waited for: the profit is what it will make once fitted, not zero. */
  profitIsExpected?: boolean; expectedTotalRials?: number | null;
};
export type ServiceLinkOption = { id: string; title: string };
type DamageOption = { id: string; amountRials: number; remainingRials: number; internalNote: string | null };
export type PaymentRow = {
  id: string; amountRials: number; method: string; paidAt: string; note: string | null; receiptId: string | null;
  terminalId?: string | null; cardId?: string | null; voidedAt?: string | null;
  voidReason?: string | null; keepForShop?: boolean;
};
export type TechServiceBillingRow = {
  id: string; title: string; agreedPriceRials: number; expectedWageRials: number | null; status: string;
};
export type Billing = {
  items: Item[]; payments: PaymentRow[];
  money: { totalRials: number; paidRials: number; balanceRials: number; partsRials: number; laborRials: number; servicesRials: number; costRials: number | null; profitRials: number | null;
    discountRials?: number; subtotalRials?: number; pendingProfitRials?: number | null };
  canEditItems: boolean; canRecordPayments: boolean; canSeeCost: boolean; requireTransferReceipt: boolean;
  /** Present for service-assigned technicians: only their services' price / expected wage. */
  myServices?: TechServiceBillingRow[];
  terminals?: { id: string; name: string; bank: string | null }[] | null; cards?: { id: string; cardNumber: string; holderName: string; bank: string | null }[] | null;
};

/** Read-only invoice for a technician: agreed price and expected wage of their assigned services. */
export function TechServiceBilling({ services }: { services: TechServiceBillingRow[] }) {
  if (services.length === 0) {
    return (
      <div className="card">
        <h3>اجرت خدمات من</h3>
        <p className="muted">خدمت سپرده‌شده‌ای برای نمایش مبلغ نیست.</p>
      </div>
    );
  }
  return (
    <div className="card">
      <h3>اجرت خدمات من</h3>
      <p className="muted small">فقط مبلغ خدمت‌هایی که به شما سپرده شده؛ پرداخت مشتری و کل فاکتور اینجا نیست.</p>
      <ul className="settings-list" style={{ marginTop: "var(--sp-3)" }}>
        {services.map((s) => (
          <li key={s.id} className="settings-row static">
            <span className="settings-row-text">
              <strong>{s.title}</strong>
              <span className="muted small">اجرت توافقی: <span className="font-num">{toman(s.agreedPriceRials)}</span></span>
              {s.expectedWageRials != null && (
                <span className="muted small">حق‌الزحمهٔ مورد انتظار شما: <span className="font-num">{toman(s.expectedWageRials)}</span></span>
              )}
            </span>
          </li>
        ))}
      </ul>
    </div>
  );
}
type CatalogRow = { id: string; kind: string; title: string; brand?: string | null; defaultPriceRials: number; defaultCostRials: number | null; defaultWarrantyDays: number | null; isActive: boolean; standardItemId?: string | null };
type Assignable = { id: string; name: string; role: string };
/** A shared starter item, with this business's remembered price (null until first used). */
type StdItem = { id: string; kind: string; title: string; category: string; brand?: string | null; priceRials: number | null; costRials: number | null; enabled?: boolean };
type StdPackage = { id: string; title: string; description: string | null; lines: { item: StdItem; quantity: number; optional: boolean }[] };
type Standard = { items: StdItem[]; packages: StdPackage[] };

/** Two kinds for the user: goods used, and work (labor and services are one; old «service» rows show as work). */
export const KIND_LABELS: Record<string, string> = { part: "کالای مصرف‌شده", labor: "اجرت و خدمات", service: "اجرت و خدمات" };
const OFFERED_KINDS: [string, string][] = [["part", "کالا (مصرفی)"], ["labor", "اجرت و خدمات"]];
export const METHOD_LABELS: Record<string, string> = { cash: "نقد", card: "کارت‌خوان", transfer: "کارت به کارت", other: "سایر" };
const WARRANTY_OPTIONS = [0, 30, 90, 180, 365];

/** Amounts: API in rials, people think in toman. Always grouped by three. */
export const toman = (rials: number) => `${formatNumber(Math.round(rials / 10))} تومان`;
const toRials = (tomanDigits: string) => (tomanDigits ? Number(tomanDigits) * 10 : 0);
const toTomanDigits = (rials: number | null | undefined) => (rials ? String(Math.round(rials / 10)) : "");

/** Layout class for qty/price rows: labor alone must not sit in the 5rem qty column (digits get clipped). */
const packageFieldsClass = (kind: string, canSeeCost: boolean) =>
  kind !== "part" ? "package-fields price-only" : canSeeCost ? "package-fields with-cost" : "package-fields";

const faDate = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { month: "long", day: "numeric", hour: "2-digit", minute: "2-digit" });

/* ───────── money bar ───────── */

/** Invoice balance card (Manus layout). `embedded` sits inside the case hero. */
export function MoneyBar({ money, onDetails, embedded = false }: {
  money: Billing["money"]; onDetails?: () => void; embedded?: boolean;
}) {
  if (money.totalRials === 0 && money.paidRials === 0) return null;
  const settled = money.balanceRials <= 0;
  const balanceLabel = money.balanceRials < 0 ? "بستانکار" : money.balanceRials === 0 ? "تسویه" : formatNumber(Math.round(Math.abs(money.balanceRials) / 10));
  return (
    <div className={embedded ? "case-hero-money inv-balance" : "inv-balance"} aria-label="مانده حساب پرونده">
      <div className="inv-balance-head">
        <div className="inv-balance-title">
          <span className="muted small">مانده حساب پرونده</span>
          <div className="inv-balance-value">
            {/* Manus: primary figure stays navy accent; green only when settled. */}
            <strong className={`font-num${settled ? " good" : ""}`}>{balanceLabel}</strong>
            {money.balanceRials !== 0 && <span className="muted small">تومان</span>}
          </div>
        </div>
        <div className="inv-balance-actions">
          <span className="inv-pill">صورت‌حساب</span>
          {onDetails && (
            <button type="button" className="link" onClick={onDetails}>ریز صورتحساب</button>
          )}
        </div>
      </div>
      <div className="inv-balance-grid">
        <div>
          <span className="muted small">جمع کالا و خدمات</span>
          <strong className="font-num">{formatNumber(Math.round(money.totalRials / 10))}</strong>
        </div>
        <div>
          <span className="muted small">پرداخت تأییدشده</span>
          <strong className="font-num">{formatNumber(Math.round(money.paidRials / 10))}</strong>
        </div>
        <div>
          <span className="muted small">مانده</span>
          <strong className="font-num">
            {money.balanceRials === 0 ? "۰" : formatNumber(Math.round(Math.abs(money.balanceRials) / 10))}
          </strong>
        </div>
      </div>
    </div>
  );
}

const kindLetter = (kind: string) => (kind === "part" ? "ک" : kind === "labor" ? "آ" : "خ");
const kindMeta = (i: Item, serviceTitle?: string | null) => {
  const link = serviceTitle ? ` · کار: ${serviceTitle}` : "";
  if (i.kind === "part") return `کالا ${formatNumber(i.quantity)} عدد${link}`;
  return `اجرت و خدمات${i.performedByName ? `، ${i.performedByName}` : ""}${link}`;
};
const purchaseTotal = (i: Item) => (i.unitCostRials == null ? null : i.unitCostRials * i.quantity);

/* ───────── items + payments section ───────── */

export function BillingSection({ caseId, billing, onChange, canAssignLabor, paySignal, vehicleKind, caseAssigneeId, canCompensate, services = [], onReceiptsChange }: {
  caseId: string; billing: Billing; onChange: (b: Billing) => void; canAssignLabor: boolean; paySignal: number; vehicleKind: string | null;
  caseAssigneeId?: string | null; canCompensate?: boolean; services?: ServiceLinkOption[]; onReceiptsChange?: () => void;
}) {
  const [standard, setStandard] = useState<Standard | null>(null);
  const [packages, setPackages] = useState(false);
  const [multi, setMulti] = useState(false);
  // The starter list for this vehicle, with remembered prices; reloaded after every save so prices stay current.
  const loadStandard = useCallback(() => {
    api<Standard>(`/api/v1/catalog/standard${vehicleKind ? `?vehicleKind=${vehicleKind}` : ""}`).then(setStandard).catch(() => {});
  }, [vehicleKind]);
  useEffect(() => { if (billing.canEditItems) loadStandard(); }, [billing.canEditItems, loadStandard]);
  const { notify } = useFeedback();
  const [editing, setEditing] = useState<{ kind: string; item?: Item } | null>(null);
  const [paying, setPaying] = useState(false);
  const [receiptUrl, setReceiptUrl] = useState<string | null>(null);
  async function openReceipt(id: string) {
    try {
      setReceiptUrl(URL.createObjectURL(await apiBlob(`/api/v1/attachments/${id}`)));
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "رسید باز نشد", "error");
    }
  }
  const [busy, setBusy] = useState(false);
  const [voidPayment, setVoidPayment] = useState<PaymentRow | null>(null);
  const [voidReason, setVoidReason] = useState("");
  const [voidKeep, setVoidKeep] = useState(true);
  const [voidError, setVoidError] = useState<string | null>(null);

  async function run(work: () => Promise<Billing>, ok: string, undo?: () => Promise<Billing>) {
    if (busy) return;
    setBusy(true);
    try {
      onChange(await work());
      notify(ok);
      loadStandard();
      if (undo) setLastUndo(() => undo);
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "خطا", "error");
    } finally {
      setBusy(false);
    }
  }
  const [lastUndo, setLastUndo] = useState<(() => Promise<Billing>) | null>(null);
  const m = billing.money;
  const canAddPayment = billing.canRecordPayments && (m.totalRials <= 0 || m.balanceRials > 0);
  // Delivery asked for a payment first: open the payment sheet (only when something is still due).
  useEffect(() => { if (paySignal > 0 && canAddPayment) setPaying(true); }, [paySignal, canAddPayment]);

  const showMoney = billing.canRecordPayments;
  const activePayments = billing.payments.filter((p) => !p.voidedAt);
  const voidedPayments = billing.payments.filter((p) => !!p.voidedAt);
  const damageComp = billing.items.filter((i) => i.customerDamageId).reduce((s, i) => s + (i.discountRials || 0), 0);
  const manualDisc = Math.max(0, (m.discountRials ?? 0) - damageComp);
  // Lines grouped under the service they belong to (doc 45 §6); lines without a service last.
  const itemGroups = [
    ...services.map((sv) => ({ key: sv.id, title: sv.title, items: billing.items.filter((i) => i.caseServiceId === sv.id) })),
    { key: "none", title: "بدون خدمت", items: billing.items.filter((i) => !i.caseServiceId || !services.some((sv) => sv.id === i.caseServiceId)) },
  ].filter((g) => g.items.length > 0);

  return (
    <>
      <section className="card inv-section" data-tour="billing">
        <header className="inv-section-head">
          <div>
            <h2 className="inv-section-title">کالا و اجرت</h2>
            <p className="muted small">اقلام ثبت‌شده در این پرونده</p>
          </div>
          {billing.items.length > 0 && (
            <span className="inv-pill">{formatNumber(billing.items.length)} ردیف</span>
          )}
        </header>

        {billing.items.length === 0 && (
          <p className="muted">هنوز کالا یا اجرتی ثبت نشده. هر کالایی که مصرف شد و هر کاری که انجام شد را این‌جا ثبت کنید تا در صورت‌حساب فراموش نشود.</p>
        )}
        <ul className="inv-items">
          {itemGroups.map((g) => (
            <Fragment key={g.key}>
              {itemGroups.length > 1 && (
                <li className="inv-group-title">
                  <span>{g.title}</span>
                  <span className="muted small">{formatNumber(g.items.length)} ردیف</span>
                </li>
              )}
              {g.items.map((i) => (
            <li key={i.id}>
                  <button
                    type="button"
                    className={`inv-item${i.customerDamageId ? " is-damage" : ""}`}
                    onClick={() => setEditing({ kind: i.kind, item: i })}
                    disabled={!billing.canEditItems}
                  >
                    <span className="inv-item-main">
                      <span className={`inv-kind-dot kind-${i.kind}`} aria-hidden="true">{kindLetter(i.kind)}</span>
                      <span className="inv-item-copy">
                        <strong className="inv-item-title">{i.title}</strong>
                        <span className="muted small">
                          {kindMeta(i, itemGroups.length > 1 ? undefined : services.find((s) => s.id === i.caseServiceId)?.title)}
                          {i.kind === "part" && showMoney && i.customerDamageId ? `، قیمت ${toman(i.unitPriceRials)}` : ""}
                          {i.status === "needed" && " · هنوز نصب نشده"}
                          {i.supplier === "customer" && " · کالای مشتری"}
                          {!!i.warrantyDays && ` · ضمانت ${formatNumber(i.warrantyDays)} روز`}
                          {!i.customerDamageId && i.discountRials > 0 && showMoney && ` · تخفیف ${toman(i.discountRials)}`}
                        </span>
                        {!i.customerDamageId && showMoney && billing.canSeeCost && purchaseTotal(i) != null && (
                          <span className="inv-item-cost">
                            <span>خرید: {toman(purchaseTotal(i)!)}</span>
                            <span className="cost-line">سود: {toman(i.profitRials ?? 0)}</span>
                          </span>
                        )}
                      </span>
                      {showMoney ? (
                        <strong className="inv-item-total font-num">
                          {i.supplier === "customer" ? "کالای مشتری" : i.status === "needed" ? "—" : toman(i.lineTotalRials)}
                        </strong>
                      ) : null}
                    </span>
                    {i.customerDamageId && (
                      <span className="inv-comp-bar">
                        <span>جبران خسارت</span>
                        <strong className="font-num">−{formatNumber(Math.round((i.discountRials || i.unitPriceRials * i.quantity) / 10))} تومان</strong>
                      </span>
                    )}
                  </button>
                </li>
                  ))}
            </Fragment>
          ))}
        </ul>

        {lastUndo && (
          <button type="button" className="link" onClick={() => { const u = lastUndo; setLastUndo(null); run(u, "بازگردانی شد"); }}>بازگردانی ردیف حذف‌شده</button>
        )}
        {billing.canEditItems && (
          <div className="quick-actions inv-actions">
            <button type="button" onClick={() => setMulti(true)}>+ ثبت کالا</button>
            <button type="button" onClick={() => setEditing({ kind: "labor" })}>+ اجرت و خدمات</button>
            {standard && standard.packages.length > 0 && <button type="button" onClick={() => setPackages(true)}>+ بسته‌ی آماده</button>}
          </div>
        )}
        {showMoney && (m.totalRials > 0 || (m.pendingProfitRials ?? 0) > 0 || damageComp > 0) && (
          <div className="inv-totals">
            {m.partsRials > 0 && <div><span>کالا</span><strong className="font-num">{toman(m.partsRials)}</strong></div>}
            {m.laborRials + m.servicesRials > 0 && <div><span>اجرت و خدمات</span><strong className="font-num">{toman(m.laborRials + m.servicesRials)}</strong></div>}
            {damageComp > 0 && <div className="damage-total"><span>جبران خسارت ثبت‌شده</span><strong className="font-num">{toman(damageComp)}</strong></div>}
            {manualDisc > 0 && <div><span>تخفیف</span><strong className="font-num">{toman(manualDisc)}</strong></div>}
            {billing.canSeeCost && m.profitRials != null && (
              <div className="cost-line"><span>سود پرونده</span><strong className="font-num">{toman(m.profitRials)}</strong></div>
            )}
            {billing.canSeeCost && (m.pendingProfitRials ?? 0) > 0 && (
              <div className="cost-line"><span>سود مورد انتظار قطعه‌های در انتظار</span><strong className="font-num">{toman(m.pendingProfitRials ?? 0)}</strong></div>
            )}
          </div>
        )}
      </section>

      {showMoney && (
        <details className="card inv-section collapsible" open={billing.payments.length > 0 || billing.canRecordPayments}>
          <summary className="inv-section-head">
            <div>
              <h2 className="inv-section-title">پرداخت و رسید</h2>
            </div>
            <span className="inv-section-meta">
              {voidedPayments.length > 0 && (
                <span className="inv-pill void">{formatNumber(voidedPayments.length)} باطل</span>
              )}
              <span className="inv-fold" aria-hidden="true" />
            </span>
          </summary>
          <div className="collapsible-body">
            <div className="inv-pay-summary">
              <span>تأییدشده</span>
              <strong className="font-num">{toman(m.paidRials)}</strong>
            </div>
            {billing.payments.length === 0 && <p className="muted">هنوز پرداختی نیست.</p>}
            <ul className="inv-pay-list">
              {[...activePayments, ...voidedPayments].map((p) => (
                <li key={p.id} className={p.voidedAt ? "is-void" : undefined}>
                  <div className="inv-pay-main">
                    <strong className="font-num">{toman(p.amountRials)}</strong>
                    <span> — {METHOD_LABELS[p.method] ?? p.method}</span>
                    <span className="muted small"> · {faDate.format(new Date(p.paidAt))}{p.note ? `، ${p.note}` : ""}</span>
                    {p.voidedAt && p.voidReason && <span className="muted small"> · علت: {p.voidReason}</span>}
                    {p.voidedAt && p.keepForShop && <span className="muted small"> · نگه برای مجموعه</span>}
                  </div>
                  <div className="inv-pay-actions">
                    {p.voidedAt
                      ? <span className="inv-pill void">باطل</span>
                      : (
                        <>
                          {p.receiptId && <button type="button" className="link" onClick={() => openReceipt(p.receiptId!)}>رسید</button>}
                          <button type="button" className="link danger" disabled={busy} onClick={() => { setVoidPayment(p); setVoidReason(""); setVoidKeep(true); setVoidError(null); }}>باطل</button>
                        </>
                      )}
                  </div>
                </li>
              ))}
            </ul>
            {canAddPayment
              ? <button type="button" className="primary block" onClick={() => setPaying(true)}>ثبت پرداخت</button>
              : m.totalRials > 0 && activePayments.length > 0 && m.balanceRials <= 0 && (
                <p className="muted small">تسویه شده.</p>
              )}
            {billing.canRecordPayments && (
              <CustomerReceipts
                caseId={caseId}
                balanceRials={m.balanceRials}
                totalRials={m.totalRials}
                embedded
                onChange={() => onReceiptsChange?.()}
              />
            )}
          </div>
        </details>
      )}

      <ItemSheet
        open={!!editing} kind={editing?.kind ?? "part"} item={editing?.item} canSeeCost={billing.canSeeCost} canAssignLabor={canAssignLabor}
        caseId={caseId} canCompensate={!!canCompensate}
        caseAssigneeId={caseAssigneeId}
        services={services}
        standard={standard?.items ?? []}
        busy={busy} onClose={() => setEditing(null)}
        onSave={(body, saveToCatalog) => run(async () => {
          if (saveToCatalog && !editing?.item) {
            await api("/api/v1/catalog", {
              body: { kind: body.kind, title: body.title, defaultPriceRials: body.unitPriceRials, defaultCostRials: body.unitCostRials, defaultWarrantyDays: body.warrantyDays },
            }).catch(() => {});
          }
          const b = editing?.item
            ? await api<Billing>(`/api/v1/cases/${caseId}/items/${editing.item.id}`, { method: "PATCH", body })
            : await api<Billing>(`/api/v1/cases/${caseId}/items`, { body });
          setEditing(null);
          return b;
        }, editing?.item ? "ذخیره شد" : `${KIND_LABELS[body.kind as string]} ثبت شد`)}
        onDelete={editing?.item ? () => {
          const id = editing.item!.id;
          run(async () => { const b = await api<Billing>(`/api/v1/cases/${caseId}/items/${id}`, { method: "DELETE" }); setEditing(null); return b; },
            "ردیف حذف شد", () => api<Billing>(`/api/v1/cases/${caseId}/items/${id}/restore`, { method: "POST" }));
        } : undefined}
      />

      <PackageSheet open={packages} packages={standard?.packages ?? []} canSeeCost={billing.canSeeCost} busy={busy} onClose={() => setPackages(false)}
        onAdd={(title, lines) => run(async () => {
          const b = await api<Billing>(`/api/v1/cases/${caseId}/items/batch`, { body: { package: title, lines } });
          setPackages(false);
          return b;
        }, `«${title}» به پرونده اضافه شد`)} />

      <MultiCatalogSheet open={multi} canSeeCost={billing.canSeeCost} busy={busy} onClose={() => setMulti(false)} services={services}
        onFreePart={() => { setMulti(false); setEditing({ kind: "part" }); }}
        onAdd={(lines) => run(async () => {
          const b = await api<Billing>(`/api/v1/cases/${caseId}/items/batch`, { body: { lines } });
          setMulti(false);
          return b;
        }, `${formatNumber(lines.length)} قلم به پرونده اضافه شد`)} />

      <BottomSheet open={!!receiptUrl} title="رسید پرداخت" onClose={() => { if (receiptUrl) URL.revokeObjectURL(receiptUrl); setReceiptUrl(null); }}>
        {receiptUrl && <img className="receipt-image" src={receiptUrl} alt="رسید پرداخت" />}
      </BottomSheet>

      <BottomSheet open={!!voidPayment} title="باطل کردن پرداخت" onClose={() => !busy && setVoidPayment(null)}>
        {voidPayment && (
          <div className="stack">
            <p>
              پرداخت <strong className="font-num">{toman(voidPayment.amountRials)}</strong>
              {" "}({METHOD_LABELS[voidPayment.method] ?? voidPayment.method})
            </p>
            <Field label="علت ابطال" error={voidError ?? undefined}>
              <input value={voidReason} onChange={(e) => { setVoidReason(e.target.value); setVoidError(null); }} maxLength={200} placeholder="مثلاً مبلغ اشتباه" />
            </Field>
            <label className="setting-row">
              <span><strong>برای مجموعه نگه داشته شود</strong></span>
              <input type="checkbox" checked={voidKeep} onChange={() => setVoidKeep((v) => !v)} />
            </label>
            <button type="button" className="danger block" disabled={busy} aria-busy={busy}
              onClick={() => {
                const reason = voidReason.trim();
                if (!reason) { setVoidError("علت ابطال لازم است."); return; }
                const id = voidPayment.id;
                const keep = voidKeep;
                setVoidPayment(null);
                run(() => api<Billing>(`/api/v1/cases/${caseId}/payments/${id}/void`, { body: { reason, keepForShop: keep } }), "پرداخت باطل شد");
              }}>
              {busy ? "در حال ابطال…" : "باطل شود"}
            </button>
            <button type="button" className="block" disabled={busy} onClick={() => setVoidPayment(null)}>انصراف</button>
          </div>
        )}
      </BottomSheet>

      <PaymentSheet open={paying} caseId={caseId} requireReceipt={billing.requireTransferReceipt} terminals={billing.terminals ?? []} cards={billing.cards ?? []} suggested={Math.max(0, m.balanceRials)} busy={busy} onClose={() => setPaying(false)}
        onSave={(body, idempotencyKey) => run(async () => {
          const b = await api<Billing>(`/api/v1/cases/${caseId}/payments`, { body, headers: { "Idempotency-Key": idempotencyKey } });
          setPaying(false);
          return b;
        }, "پرداخت ثبت شد")} />
    </>
  );
}

/* ───────── item sheet ───────── */

const norm = (x: string) => x.replace(/[‌\s]/g, "").replace(/ي/g, "ی").replace(/ك/g, "ک").toLowerCase();

/**
 * A ready-made package («تعویض روغن»…): pick one, tick the lines that apply, check the quantities and prices
 * (remembered from last time), and add them all at once.
 */
function PackageSheet({ open, packages, canSeeCost, busy, onClose, onAdd }: {
  open: boolean; packages: StdPackage[]; canSeeCost: boolean; busy: boolean; onClose: () => void;
  onAdd: (title: string, lines: Record<string, unknown>[]) => void;
}) {
  const [chosen, setChosen] = useState<StdPackage | null>(null);
  const [rows, setRows] = useState<{ on: boolean; qty: string; price: string; cost: string }[]>([]);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (!open) setChosen(null); }, [open]);

  function choose(p: StdPackage) {
    setChosen(p);
    setError(null);
    setRows(p.lines.map((l) => ({ on: !l.optional, qty: String(l.quantity), price: toTomanDigits(l.item.priceRials), cost: toTomanDigits(l.item.costRials) })));
  }
  const set = (i: number, patch: Partial<{ on: boolean; qty: string; price: string; cost: string }>) =>
    setRows((r) => r.map((x, k) => (k === i ? { ...x, ...patch } : x)));

  function add() {
    if (!chosen) return;
    const picked = chosen.lines.map((l, i) => ({ l, r: rows[i] })).filter((x) => x.r.on);
    if (picked.length === 0) { setError("دست‌کم یک ردیف را انتخاب کنید."); return; }
    if (picked.some((x) => !(Number(x.r.qty) > 0))) { setError("تعداد هر ردیف را بنویسید."); return; }
    if (picked.some((x) => canSeeCost && x.r.cost && x.r.price && toRials(x.r.cost) > toRials(x.r.price))) {
      setError("قیمت فروش هیچ ردیفی نباید از قیمت خریدش کمتر باشد."); return;
    }
    onAdd(chosen.title, picked.map(({ l, r }) => {
      const line: Record<string, unknown> = { standardItemId: l.item.id, quantity: Number(r.qty), unitPriceRials: toRials(r.price) };
      if (canSeeCost && r.cost) line.unitCostRials = toRials(r.cost);
      return line;
    }));
  }

  const total = chosen ? chosen.lines.reduce((sum, _l, i) => sum + (rows[i]?.on ? toRials(rows[i].price) * (Number(rows[i].qty) || 0) : 0), 0) : 0;
  return (
    <BottomSheet open={open} title={chosen ? chosen.title : "بسته‌ی آماده"} onClose={onClose}>
      {!chosen ? (
        <>
          <p className="muted small">ردیف‌های هر بسته با یک لمس به پرونده اضافه می‌شوند؛ قیمت‌ها از دفعه‌ی قبل می‌آیند و قابل تغییرند.</p>
          {packages.map((p) => <SheetOption key={p.id} label={p.title} hint={p.description ?? undefined} onClick={() => choose(p)} />)}
        </>
      ) : (
        <>
          <button type="button" className="link" onClick={() => setChosen(null)}>→ بسته‌های دیگر</button>
          <ul className="package-lines">
            {chosen.lines.map((l, i) => (
              <li key={l.item.id} className={rows[i]?.on ? "" : "off"}>
                <label className="check">
                  <input type="checkbox" checked={rows[i]?.on ?? false} onChange={(e) => set(i, { on: e.target.checked })} />
                  <span>{l.item.title}{l.optional && <span className="muted small"> (اختیاری)</span>}</span>
                </label>
                {rows[i]?.on && (
                  <div className={packageFieldsClass(l.item.kind, canSeeCost)}>
                    <Field label="تعداد">
                      <input inputMode="decimal" dir="ltr" className="font-num" value={rows[i].qty}
                        onChange={(e) => set(i, { qty: toLatinDigits(e.target.value).replace(/[٫،,]/g, ".").replace(/[^\d.]/g, "").slice(0, 6) })} />
                    </Field>
                    {canSeeCost && l.item.kind === "part" && (
                      <Field label="خرید هر عدد"><NumberInput value={rows[i].cost} onChange={(v) => set(i, { cost: v })} max={11} suffix="تومان" /></Field>
                    )}
                    <Field label={l.item.kind === "part" ? "فروش هر عدد" : "اجرت"}>
                      <NumberInput value={rows[i].price} onChange={(v) => set(i, { price: v })} max={11} suffix="تومان" />
                    </Field>
                  </div>
                )}
              </li>
            ))}
          </ul>
          <div className="sheet-actions">
            {error && <span className="error" role="alert">{error}</span>}
            <p className="sheet-total"><span>جمع</span><strong className="font-num">{toman(total)}</strong></p>
            <button type="button" className="primary block" disabled={busy} aria-busy={busy} onClick={add}>
              {busy ? "در حال افزودن…" : "افزودن به پرونده"}
            </button>
          </div>
        </>
      )}
    </BottomSheet>
  );
}


/**
 * Pick several shop-catalog lines at once (docs/21 item ۱۲ / docs/22 batch add): search, tick, set qty/price, one save.
 * Ready-made packages stay separate — this is for independent catalog items, not a named package.
 */
export function MultiCatalogSheet({ open, canSeeCost, busy, onClose, onAdd, onFreePart, mode = "items", services = [], serviceId = null, lockService = false }: {
  open: boolean; canSeeCost: boolean; busy: boolean; onClose: () => void;
  onAdd: (lines: Record<string, unknown>[]) => void;
  /** Escape hatch: one-off part (or service) not in the shop catalog. */
  onFreePart?: () => void;
  /** «items»: goods and work onto the invoice. «services»: new case services picked from the labor list (doc 45 §4). */
  mode?: "items" | "services";
  /** Items mode: the case's services, so every picked line can belong to one (doc 45 §6). */
  services?: ServiceLinkOption[];
  serviceId?: string | null;
  /** Opened from a service card: the service is fixed. */
  lockService?: boolean;
}) {
  type PickRow = { item: CatalogRow; qty: string; price: string; cost: string };
  const forServices = mode === "services";
  const [q, setQ] = useState("");
  const [kindFilter, setKindFilter] = useState<"all" | "part" | "work">(forServices ? "work" : "all");
  const [catalog, setCatalog] = useState<CatalogRow[]>([]);
  const [loading, setLoading] = useState(false);
  const [picked, setPicked] = useState<Record<string, PickRow>>({});
  const [error, setError] = useState<string | null>(null);
  const [linkTo, setLinkTo] = useState<string | null>(serviceId);
  const [pickService, setPickService] = useState(false);

  useEffect(() => {
    if (open) setLinkTo(serviceId ?? (services.length === 1 ? services[0]!.id : null));
  }, [open, serviceId, services]);

  useEffect(() => {
    if (!open) { setQ(""); setKindFilter(forServices ? "work" : "all"); setPicked({}); setError(null); setCatalog([]); return; }
    const term = q.trim();
    const t = setTimeout(() => {
      setLoading(true);
      const params = new URLSearchParams();
      if (term.length >= 1) params.set("q", term);
      if (kindFilter === "part") params.set("kind", "part");
      // Labor and legacy «service» share one filter: omit kind and filter client-side.
      const qs = params.toString();
      api<CatalogRow[]>(`/api/v1/catalog${qs ? `?${qs}` : ""}`)
        .then((rows) => {
          const active = rows.filter((r) => r.isActive !== false);
          if (kindFilter === "work") setCatalog(active.filter((r) => r.kind !== "part"));
          else setCatalog(active);
        })
        .catch(() => setCatalog([]))
        .finally(() => setLoading(false));
    }, term ? 200 : 0);
    return () => clearTimeout(t);
  }, [open, q, kindFilter, forServices]);

  function toggle(row: CatalogRow) {
    setError(null);
    setPicked((prev) => {
      if (prev[row.id]) {
        const next = { ...prev };
        delete next[row.id];
        return next;
      }
      if (Object.keys(prev).length >= (forServices ? 20 : 30)) {
        setError(forServices ? "حداکثر ۲۰ خدمت در یک نوبت." : "حداکثر ۳۰ قلم در یک نوبت.");
        return prev;
      }
      return {
        ...prev,
        [row.id]: {
          item: row,
          qty: "1",
          price: toTomanDigits(row.defaultPriceRials),
          cost: toTomanDigits(row.defaultCostRials),
        },
      };
    });
  }

  const setField = (id: string, patch: Partial<PickRow>) =>
    setPicked((prev) => (prev[id] ? { ...prev, [id]: { ...prev[id], ...patch } } : prev));

  const selected = Object.values(picked);
  const total = selected.reduce((sum, r) => sum + toRials(r.price) * (Number(r.qty) || 0), 0);
  const linkedTitle = services.find((s) => s.id === linkTo)?.title;

  // Keep ticked rows visible even when they fall out of the current search/filter list.
  const listedIds = new Set(catalog.map((c) => c.id));
  const orphanPicks = selected.filter((r) => !listedIds.has(r.item.id));

  function add() {
    if (selected.length === 0) { setError(forServices ? "دست‌کم یک خدمت را انتخاب کنید." : "دست‌کم یک قلم را انتخاب کنید."); return; }
    if (forServices) {
      onAdd(selected.map((r) => ({ catalogItemId: r.item.id, agreedPriceRials: r.price ? toRials(r.price) : null })));
      return;
    }
    if (selected.some((r) => !(Number(r.qty) > 0))) { setError("تعداد هر ردیف را بنویسید."); return; }
    if (selected.some((r) => canSeeCost && r.item.kind === "part" && r.cost && r.price && toRials(r.cost) > toRials(r.price))) {
      setError("قیمت فروش هیچ ردیفی نباید از قیمت خریدش کمتر باشد."); return;
    }
    onAdd(selected.map((r) => {
      const line: Record<string, unknown> = {
        catalogItemId: r.item.id,
        quantity: r.item.kind === "part" ? Number(r.qty) : 1,
        unitPriceRials: toRials(r.price),
      };
      if (canSeeCost && r.item.kind === "part" && r.cost) line.unitCostRials = toRials(r.cost);
      if (linkTo) line.caseServiceId = linkTo;
      return line;
    }));
  }

  const row = (r: PickRow | undefined, item: CatalogRow, on: boolean, key: string) => (
    <li key={key} className={on ? "" : "off"}>
      <label className="check">
        <input type="checkbox" checked={on} onChange={() => toggle(item)} />
        <span>{item.title} {!forServices && <span className="muted small">({KIND_LABELS[item.kind] ?? item.kind})</span>}</span>
      </label>
      {on && r && (
        <div className={packageFieldsClass(forServices ? "labor" : item.kind, canSeeCost)}>
          {!forServices && item.kind === "part" && (
            <Field label="تعداد">
              <input inputMode="decimal" dir="ltr" className="font-num" value={r.qty}
                onChange={(e) => setField(item.id, { qty: toLatinDigits(e.target.value).replace(/[٫،,]/g, ".").replace(/[^\d.]/g, "").slice(0, 6) })} />
            </Field>
          )}
          {!forServices && canSeeCost && item.kind === "part" && (
            <Field label="خرید هر عدد"><NumberInput value={r.cost} onChange={(v) => setField(item.id, { cost: v })} max={11} suffix="تومان" /></Field>
          )}
          <Field label={forServices ? "مبلغ خدمت" : item.kind === "part" ? "فروش هر عدد" : "اجرت"}>
            <NumberInput value={r.price} onChange={(v) => setField(item.id, { price: v })} max={11} suffix="تومان" />
          </Field>
        </div>
      )}
    </li>
  );

  const addLabel = forServices
    ? (selected.length === 0 ? "افزودن خدمت" : `افزودن ${formatNumber(selected.length)} خدمت`)
    : (selected.length === 0 ? "افزودن به پرونده" : `افزودن ${formatNumber(selected.length)} قلم به پرونده`);

  return (
    <BottomSheet
      open={open}
      title={forServices ? "افزودن خدمت" : "ثبت کالا"}
      onClose={onClose}
      footer={(
        <>
          {error && <span className="error" role="alert">{error}</span>}
          {selected.length > 0 && (
            <p className="sheet-total">
              <span>{formatNumber(selected.length)} {forServices ? "خدمت" : "قلم"}{linkedTitle && !forServices ? ` · برای «${linkedTitle}»` : ""}</span>
              <strong className="font-num">{toman(total)}</strong>
            </p>
          )}
          <button type="button" className="primary block" disabled={busy || selected.length === 0} aria-busy={busy} onClick={add}>
            {busy ? "در حال افزودن…" : addLabel}
          </button>
        </>
      )}
    >
      <p className="muted small">
        {forServices
          ? "از اجرت‌های فهرست قیمت انتخاب کنید؛ هر کدام یک خدمت با مبلغ و ردیف اجرت خودش می‌شود."
          : "از لیست فروشگاه چند قلم را یک‌جا انتخاب کنید؛ تعداد و قیمت را چک کنید و همه را با هم به پرونده بزنید."}
      </p>
      {!forServices && services.length > 0 && (
        <Field label="برای کدام خدمت؟">
          {lockService
            ? <p className="small"><strong>{linkedTitle ?? "—"}</strong></p>
            : <SelectField label={linkedTitle} placeholder="بدون خدمت" onOpen={() => setPickService(true)} />}
        </Field>
      )}
      {onFreePart && (
        <button type="button" className="link" onClick={onFreePart}>{forServices ? "خدمت خارج از لیست…" : "قلم خارج از لیست…"}</button>
      )}
      {!forServices && (
        <div className="segmented wide" role="group" aria-label="نوع قلم">
          <button type="button" className={kindFilter === "all" ? "on" : ""} onClick={() => setKindFilter("all")}>همه</button>
          <button type="button" className={kindFilter === "part" ? "on" : ""} onClick={() => setKindFilter("part")}>کالا</button>
          <button type="button" className={kindFilter === "work" ? "on" : ""} onClick={() => setKindFilter("work")}>اجرت</button>
        </div>
      )}
      <Field label="جستجو">
        <input
          value={q}
          onChange={(e) => setQ(e.target.value)}
          placeholder={forServices ? "نام اجرت یا خدمت…" : "نام کالا یا اجرت…"}
          autoComplete="off"
          enterKeyHint="search"
        />
      </Field>
      {loading && catalog.length === 0 && <Skeleton variant="lines" count={4} />}
      {!loading && catalog.length === 0 && selected.length === 0 && (
        <p className="muted">
          {forServices
            ? "هنوز اجرتی در فهرست قیمت نیست. از تنظیمات → فروش اجرت‌ها را اضافه کنید، یا «خدمت خارج از لیست» را بزنید."
            : "هنوز قلمی در لیست فروشگاه نیست. اول از تنظیمات → فروش یک کالا یا اجرت اضافه کنید، یا همین‌جا تکی ثبت کنید."}
        </p>
      )}
      <ul className="package-lines multi-catalog-lines">
        {orphanPicks.map((r) => row(r, r.item, true, `sel-${r.item.id}`))}
        {catalog.map((c) => row(picked[c.id], c, !!picked[c.id], c.id))}
      </ul>
      {!forServices && (
        <SelectSheet
          open={pickService}
          title="برای کدام خدمت؟"
          items={services.map((x) => ({ value: x.id, label: x.title }))}
          value={linkTo}
          noneLabel="بدون خدمت"
          onClose={() => setPickService(false)}
          onSelect={(v) => { setLinkTo(v); setPickService(false); }}
        />
      )}
    </BottomSheet>
  );
}

function ItemSheet({ open, kind: initialKind, item, canSeeCost, canAssignLabor, caseId, canCompensate, caseAssigneeId, services = [], standard, busy, onClose, onSave, onDelete }: {
  open: boolean; kind: string; item?: Item; canSeeCost: boolean; canAssignLabor: boolean; caseId: string; canCompensate: boolean;
  caseAssigneeId?: string | null; services?: ServiceLinkOption[]; standard: StdItem[]; busy: boolean;
  onClose: () => void; onSave: (body: Record<string, unknown>, saveToCatalog: boolean) => void; onDelete?: () => void;
}) {
  const [kind, setKind] = useState(initialKind);
  const [title, setTitle] = useState("");
  const [qty, setQty] = useState("1");
  const [price, setPrice] = useState("");
  const [cost, setCost] = useState("");
  const [discount, setDiscount] = useState("");
  const [supplier, setSupplier] = useState("shop");
  const [status, setStatus] = useState("used");
  const [warranty, setWarranty] = useState(0);
  const [performedBy, setPerformedBy] = useState("");
  const [caseServiceId, setCaseServiceId] = useState("");
  const [catalogId, setCatalogId] = useState<string | null>(null);
  const [standardId, setStandardId] = useState<string | null>(null);
  const [showAll, setShowAll] = useState(false);
  const [saveToCatalog, setSaveToCatalog] = useState(false);
  const [suggestions, setSuggestions] = useState<CatalogRow[]>([]);
  const [staff, setStaff] = useState<Assignable[]>([]);
  const [damages, setDamages] = useState<DamageOption[]>([]);
  const [asCompensation, setAsCompensation] = useState(false);
  const [damageId, setDamageId] = useState("");
  const [excessMode, setExcessMode] = useState("customer_purchase");
  const [error, setError] = useState<string | null>(null);
  const [picker, setPicker] = useState<"damage" | "service" | "performer" | null>(null);

  useEffect(() => {
    if (!open) return;
    setKind(item?.kind ?? initialKind);
    setTitle(item?.title ?? "");
    setQty(item ? String(item.quantity) : "1");
    setPrice(toTomanDigits(item?.unitPriceRials));
    setCost(toTomanDigits(item?.unitCostRials));
    setDiscount(toTomanDigits(item?.discountRials));
    setSupplier(item?.supplier ?? "shop");
    setStatus(item?.status ?? "used");
    setWarranty(item?.warrantyDays ?? 0);
    // New labor/service: prefer case assignee; edit keeps the saved performer.
    setPerformedBy(item?.performedBy ?? caseAssigneeId ?? "");
    setCaseServiceId(item?.caseServiceId ?? (services.length === 1 ? services[0]!.id : ""));
    setCatalogId(null);
    setStandardId(null);
    setShowAll(false);
    setSaveToCatalog(false);
    setAsCompensation(!!item?.customerDamageId);
    setDamageId(item?.customerDamageId ?? "");
    setExcessMode(item?.compensationExcessMode ?? "customer_purchase");
    setError(null);
    if (canAssignLabor) api<Assignable[]>("/api/v1/staff/assignable").then(setStaff).catch(() => {});
    if (canCompensate) {
      api<DamageOption[]>(`/api/v1/cases/${caseId}/customer-damages`)
        .then((rows) => setDamages(rows.filter((r) => r.remainingRials > 0 || r.id === item?.customerDamageId)))
        .catch(() => setDamages([]));
    } else setDamages([]);
  }, [open, item, initialKind, canAssignLabor, caseAssigneeId, canCompensate, caseId, services]);

  useEffect(() => {
    if (!open || item || title.trim().length < 2 || catalogId) { setSuggestions([]); return; }
    const t = setTimeout(() => {
      api<CatalogRow[]>(`/api/v1/catalog?kind=${kind}&q=${encodeURIComponent(title.trim())}`).then(setSuggestions).catch(() => {});
    }, 200);
    return () => clearTimeout(t);
  }, [open, item, title, kind, catalogId]);

  function stdLabel(x: StdItem) {
    return x.brand ? `${x.title} · ${x.brand}` : x.title;
  }

  function pickStandard(x: StdItem) {
    setStandardId(x.id);
    setCatalogId(null);
    setTitle(x.title);
    setPrice(toTomanDigits(x.priceRials));
    setCost(toTomanDigits(x.costRials));
    setSuggestions([]);
  }

  function pick(c: CatalogRow) {
    setStandardId(null);
    setCatalogId(c.id);
    setTitle(c.title);
    setPrice(toTomanDigits(c.defaultPriceRials));
    if (c.defaultCostRials != null) setCost(toTomanDigits(c.defaultCostRials));
    setWarranty(c.defaultWarrantyDays ?? 0);
    setSuggestions([]);
  }

  const showCost = canSeeCost && supplier === "shop" && kind === "part";
  const costError = showCost && cost && price && toRials(cost) > toRials(price) ? "قیمت فروش نباید از قیمت خرید کمتر باشد." : null;

  function submit(e: FormEvent) {
    e.preventDefault();
    if (costError) return;
    if (!title.trim()) { setError("عنوان را بنویسید."); return; }
    const goods = kind === "part";
    // Work is one line with one amount: no quantity, purchase price or warranty.
    const q = goods ? Number(toLatinDigits(qty).replace(/[٫،,]/g, ".").replace(/[^\d.]/g, "")) : 1;
    if (!(q > 0)) { setError("تعداد نامعتبر است."); return; }
    const body: Record<string, unknown> = {
      kind, title: title.trim(), quantity: q, unitPriceRials: toRials(price),
      status: goods ? status : "used", warrantyDays: goods ? warranty : 0,
    };
    if (goods) body.supplier = supplier;
    if (goods && canSeeCost && cost) body.unitCostRials = toRials(cost);
    if (kind !== "part" && performedBy) body.performedBy = performedBy;
    if (catalogId) body.catalogItemId = catalogId;
    else if (standardId) body.standardItemId = standardId;
    if (caseServiceId) body.caseServiceId = caseServiceId;
    else if (item?.caseServiceId) body.clearCaseServiceId = true;

    const wantComp = goods && supplier === "shop" && asCompensation && !!damageId;
    if (wantComp) {
      body.customerDamageId = damageId;
      const gross = toRials(price) * q;
      const rem = damages.find((d) => d.id === damageId)?.remainingRials ?? 0;
      if (gross > rem) body.compensationExcessMode = excessMode;
    } else if (item?.customerDamageId) {
      body.clearCompensation = true;
      body.discountRials = toRials(discount);
    } else {
      body.discountRials = toRials(discount);
    }
    onSave(body, saveToCatalog && !standardId);
  }

  const selectedDamage = damages.find((d) => d.id === damageId);
  const lineGross = (Number(toLatinDigits(qty).replace(/[^\d.]/g, "")) || 0) * toRials(price);
  const needsExcess = !!(selectedDamage && lineGross > selectedDamage.remainingRials);

  return (
    <BottomSheet open={open} title={item ? `ویرایش ${KIND_LABELS[kind]}` : `افزودن ${KIND_LABELS[kind]}`} onClose={onClose}>
      <form onSubmit={submit} noValidate>
        {!item && (
          <div className="segmented wide" role="radiogroup" aria-label="نوع">
            {OFFERED_KINDS.map(([k, label]) => (
              <button type="button" key={k} role="radio" aria-checked={kind === k} className={kind === k ? "on" : ""} onClick={() => { setKind(k); setCatalogId(null); setStandardId(null); }}>{label}</button>
            ))}
          </div>
        )}
        <Field label={kind === "part" ? "نام کالا" : "شرح کار یا خدمت"} error={error}>
          <div className="input-clear">
            <input value={title} onChange={(e) => { setTitle(e.target.value); setCatalogId(null); setStandardId(null); }} maxLength={120} autoComplete="off" />
            {!item && title && (
              <button type="button" className="clear-x" aria-label="پاک کردن انتخاب" onClick={() => {
                setTitle(""); setCatalogId(null); setStandardId(null); setPrice(""); setCost(""); setWarranty(0); setSuggestions([]);
              }}>×</button>
            )}
          </div>
        </Field>
        {(() => {
          if (item || catalogId || standardId) return null;
          const mine = kind === "part" ? standard.filter((x) => x.kind === "part") : standard.filter((x) => x.kind !== "part");
          const q = norm(title.trim());
          const known = new Set(suggestions.map((s) => norm(s.title)));
          const matches = q.length >= 2
            ? mine.filter((x) => (norm(x.title).includes(q) || norm(x.brand ?? "").includes(q)) && !known.has(norm(x.title))).slice(0, 6)
            : [];
          if (suggestions.length > 0 || matches.length > 0)
            return (
              <div className="suggestions">
                {suggestions.map((s) => (
                  <button type="button" key={s.id} className="suggestion" onClick={() => pick(s)}>
                    <span>{s.brand ? `${s.title} · ${s.brand}` : s.title}</span><span className="muted small font-num">{toman(s.defaultPriceRials)}</span>
                  </button>
                ))}
                {matches.map((x) => (
                  <button type="button" key={x.id} className="suggestion" onClick={() => pickStandard(x)}>
                    <span>{stdLabel(x)}</span><span className="muted small">{x.priceRials ? toman(x.priceRials) : x.category}</span>
                  </button>
                ))}
              </div>
            );
          // Nothing typed yet: the common ones for this vehicle, one tap away.
          if (q.length > 0 || mine.length === 0) return null;
          const shown = showAll ? mine : mine.slice(0, 10);
          return (
            <div className="field">
              <span className="label">پرمصرف‌ها برای این وسیله</span>
              <div className="chips">
                {shown.map((x) => (
                  <button type="button" key={x.id} className="chip-button" onClick={() => pickStandard(x)}>{stdLabel(x)}</button>
                ))}
                {!showAll && mine.length > 10 && <button type="button" className="chip-button" onClick={() => setShowAll(true)}>بیشتر…</button>}
              </div>
            </div>
          );
        })()}

        {kind === "part" && (
          <div className="segmented wide" role="radiogroup" aria-label="تأمین کالا">
            <button type="button" role="radio" aria-checked={supplier === "shop"} className={supplier === "shop" ? "on" : ""} onClick={() => setSupplier("shop")}>از تعمیرگاه</button>
            <button type="button" role="radio" aria-checked={supplier === "customer"} className={supplier === "customer" ? "on" : ""} onClick={() => setSupplier("customer")}>مشتری آورده</button>
          </div>
        )}

        {/* Purchase price first, then the sale price it must not undercut. */}
        {showCost && (
          <Field label="قیمت خرید هر عدد (فقط شما می‌بینید)">
            <NumberInput value={cost} onChange={setCost} max={11} suffix="تومان" />
          </Field>
        )}
        <Field label={kind !== "part" ? "مبلغ اجرت" : supplier === "customer" ? "قیمت (برای سابقه)" : "قیمت فروش هر عدد"} error={costError}>
          <NumberInput value={price} onChange={setPrice} max={11} suffix="تومان" />
        </Field>
        {kind === "part" ? (
          <div className="grid-2">
            <Field label="تعداد">
              <input inputMode="decimal" dir="ltr" className="font-num" value={qty} onChange={(e) => setQty(toLatinDigits(e.target.value).replace(/[٫،,]/g, ".").replace(/[^\d.]/g, "").slice(0, 7))} />
            </Field>
            <Field label="تخفیف این ردیف">
              <NumberInput value={discount} onChange={setDiscount} max={11} suffix="تومان" />
            </Field>
          </div>
        ) : (
          <Field label="تخفیف">
            <NumberInput value={discount} onChange={setDiscount} max={11} suffix="تومان" />
          </Field>
        )}

        {kind === "part" && (
          <label className="check">
            <input type="checkbox" checked={status === "needed"} onChange={(e) => setStatus(e.target.checked ? "needed" : "used")} />
            <span>هنوز نصب نشده (منتظر قطعه) — در صورت‌حساب حساب نمی‌شود</span>
          </label>
        )}

        {canCompensate && kind === "part" && supplier === "shop" && (
          <div className="comp-block">
            <label className="check">
              <input type="checkbox" checked={asCompensation}
                onChange={(e) => {
                  setAsCompensation(e.target.checked);
                  if (!e.target.checked) setDamageId("");
                }}
                disabled={damages.length === 0 && !item?.customerDamageId} />
              <span>جبران خسارت مشتری با این قطعه (قیمت فروش)</span>
            </label>
            {asCompensation && (
              <>
                {damages.length === 0 ? (
                  <p className="muted small">گزارش خسارت فعالی با مانده نیست. اول در بخش «خسارت به مشتری» ثبت کنید.</p>
                ) : (
                  <Field label="گزارش خسارت">
                    <SelectField
                      label={damages.find((d) => d.id === damageId) ? `مانده ${toman(damages.find((d) => d.id === damageId)!.remainingRials)}` : undefined}
                      placeholder="انتخاب کنید…" invalid={!damageId} onOpen={() => setPicker("damage")} />
                  </Field>
                )}
                {needsExcess && (
                  <div className="field">
                    <span className="label">قیمت قطعه از مانده بیشتر است — مابه‌التفاوت</span>
                    <div className="segmented wide" role="radiogroup" aria-label="مسیر مابه‌التفاوت">
                      <button type="button" role="radio" aria-checked={excessMode === "customer_purchase"}
                        className={excessMode === "customer_purchase" ? "on" : ""}
                        onClick={() => setExcessMode("customer_purchase")}>خرید مشتری</button>
                      <button type="button" role="radio" aria-checked={excessMode === "shop_loss"}
                        className={excessMode === "shop_loss" ? "on" : ""}
                        onClick={() => setExcessMode("shop_loss")}>زیان مجموعه</button>
                    </div>
                  </div>
                )}
                <p className="hint">بخش جبران‌شده از فاکتور مشتری کم می‌شود؛ تخفیف دستی روی این ردیف اعمال نمی‌شود.</p>
              </>
            )}
          </div>
        )}

        {services.length > 0 && (
          <Field label="برای کدام خدمت؟">
            <SelectField label={services.find((x) => x.id === caseServiceId)?.title} placeholder="بدون خدمت" onOpen={() => setPicker("service")} />
          </Field>
        )}

        {kind !== "part" && canAssignLabor && staff.length > 0 && (
          <Field label="انجام‌دهنده">
            <SelectField label={staff.find((x) => x.id === performedBy)?.name} placeholder="خودم" onOpen={() => setPicker("performer")} />
          </Field>
        )}

        {kind === "part" && <div className="field">
          <span className="label">ضمانت</span>
          <div className="chips">
            {WARRANTY_OPTIONS.map((d) => (
              <button type="button" key={d} className={`chip-button${warranty === d ? " active" : ""}`} onClick={() => setWarranty(d)}>
                {d === 0 ? "ندارد" : `${formatNumber(d)} روز`}
              </button>
            ))}
          </div>
        </div>}

        {standardId && <p className="hint">قیمتی که این‌جا ثبت کنید، دفعه‌ی بعد خودش می‌آید.</p>}
        {!item && !catalogId && !standardId && title.trim() && (
          <label className="check">
            <input type="checkbox" checked={saveToCatalog} onChange={(e) => setSaveToCatalog(e.target.checked)} />
            <span>در فهرست قیمت ذخیره شود</span>
          </label>
        )}

        <div className="sheet-actions">
          <button className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره"}</button>
          {onDelete && <SheetOption label="حذف این ردیف" tone="danger" disabled={busy} onClick={onDelete} />}
        </div>
      </form>
      <SelectSheet open={picker === "damage"} title="گزارش خسارت" value={damageId || null}
        items={damages.map((d) => ({ value: d.id, label: `مانده ${toman(d.remainingRials)}`, hint: d.internalNote?.slice(0, 60) ?? undefined }))}
        onClose={() => setPicker(null)} onSelect={(v) => { setDamageId(v ?? ""); setPicker(null); }} />
      <SelectSheet open={picker === "service"} title="برای کدام خدمت؟" value={caseServiceId || null} noneLabel="بدون خدمت"
        items={services.map((x) => ({ value: x.id, label: x.title }))}
        onClose={() => setPicker(null)} onSelect={(v) => { setCaseServiceId(v ?? ""); setPicker(null); }} />
      <SelectSheet open={picker === "performer"} title="انجام‌دهنده" value={performedBy || null} noneLabel="خودم"
        items={staff.map((x) => ({ value: x.id, label: x.name, hint: caseAssigneeId === x.id ? "مسئول پرونده" : undefined }))}
        onClose={() => setPicker(null)} onSelect={(v) => { setPerformedBy(v ?? ""); setPicker(null); }} />
    </BottomSheet>
  );
}

/* ───────── payment sheet ───────── */

function PaymentSheet({ open, caseId, requireReceipt, terminals, cards, suggested, busy, onClose, onSave }: {
  open: boolean; caseId: string; requireReceipt: boolean; suggested: number; busy: boolean; onClose: () => void;
  terminals: { id: string; name: string; bank: string | null }[]; cards: { id: string; cardNumber: string; holderName: string; bank: string | null }[];
  onSave: (body: { amountRials: number; method: string; note?: string; receiptId?: string; terminalId?: string; cardId?: string }, idempotencyKey: string) => void;
}) {
  const [amount, setAmount] = useState("");
  const [method, setMethod] = useState("card");
  const [terminalId, setTerminalId] = useState("");
  const [cardId, setCardId] = useState("");
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [receipt, setReceipt] = useState<{ id: string; url: string } | null>(null);
  const [uploading, setUploading] = useState(false);
  const [idempotencyKey, setIdempotencyKey] = useState(() => crypto.randomUUID());

  useEffect(() => {
    if (!open) return;
    setAmount(suggested > 0 ? String(Math.round(suggested / 10)) : "");
    setMethod("card");
    setTerminalId("");
    setCardId("");
    setNote("");
    setError(null);
    setReceipt(null);
    setIdempotencyKey(crypto.randomUUID());
  }, [open, suggested]);

  async function upload(files: FileList | null) {
    const file = files?.[0];
    if (!file) return;
    setUploading(true);
    setError(null);
    try {
      const blob = await compress(file, COMPRESS_RECEIPT);
      const form = new FormData();
      form.append("file", blob, "receipt.jpg");
      form.append("purpose", "receipt");
      const r = await api<{ id: string }>(`/api/v1/cases/${caseId}/attachments`, { body: form });
      setReceipt({ id: r.id, url: URL.createObjectURL(blob) });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "بارگذاری رسید انجام نشد.");
    } finally {
      setUploading(false);
    }
  }

  const needsReceipt = requireReceipt && method === "transfer";
  function submit(e: FormEvent) {
    e.preventDefault();
    if (!amount) { setError("مبلغ را وارد کنید."); return; }
    if (needsReceipt && !receipt) { setError("برای کارت به کارت، عکس رسید را بارگذاری کنید."); return; }
    onSave({ amountRials: toRials(amount), method, note: note.trim() || undefined, receiptId: receipt?.id,
      terminalId: method === "card" && terminalId ? terminalId : undefined, cardId: method === "transfer" && cardId ? cardId : undefined }, idempotencyKey);
  }

  return (
    <BottomSheet open={open} title="ثبت پرداخت" onClose={onClose}>
      <form onSubmit={submit} noValidate>
        <Field label={suggested > 0 ? `مبلغ (مانده: ${toman(suggested)})` : "مبلغ (بیعانه یا پیش‌پرداخت)"}>
          <NumberInput value={amount} onChange={setAmount} max={11} suffix="تومان" />
        </Field>
        <div className="chips" role="radiogroup" aria-label="روش پرداخت">
          {Object.entries(METHOD_LABELS).map(([k, label]) => (
            <button type="button" key={k} role="radio" aria-checked={method === k} className={`chip-button${method === k ? " active" : ""}`} onClick={() => setMethod(k)}>{label}</button>
          ))}
        </div>
        {method === "card" && terminals.length > 0 && (
          <div className="chips" role="radiogroup" aria-label="کارتخوان">
            {terminals.map((t) => (
              <button type="button" key={t.id} role="radio" aria-checked={terminalId === t.id} className={`chip-button${terminalId === t.id ? " active" : ""}`}
                onClick={() => setTerminalId(terminalId === t.id ? "" : t.id)}>{t.name}</button>
            ))}
          </div>
        )}
        {method === "transfer" && cards.length > 0 && (
          <div className="chips" role="radiogroup" aria-label="کارت مقصد">
            {cards.map((c) => (
              <button type="button" key={c.id} role="radio" aria-checked={cardId === c.id} className={`chip-button${cardId === c.id ? " active" : ""}`}
                onClick={() => setCardId(cardId === c.id ? "" : c.id)}>{c.holderName} · {c.cardNumber.slice(-4)}</button>
            ))}
          </div>
        )}
        <div className="field">
          <span className="label">عکس رسید واریز {needsReceipt ? "(لازم)" : "(اختیاری)"}</span>
          {receipt ? (
            <div className="receipt-picked">
              <img src={receipt.url} alt="رسید انتخاب‌شده" />
              <button type="button" className="link danger" onClick={() => setReceipt(null)}>برداشتن</button>
            </div>
          ) : (
            <label className={`button receipt-button${uploading ? " busy" : ""}`} aria-busy={uploading}>
              <input type="file" accept="image/*" hidden disabled={uploading} onChange={(e) => { void upload(e.target.files); e.target.value = ""; }} />
              {uploading ? "در حال بارگذاری رسید…" : "عکس رسید (دوربین یا گالری)"}
            </label>
          )}
        </div>
        <Field label="توضیح (اختیاری)">
          <input value={note} onChange={(e) => setNote(e.target.value)} maxLength={300} placeholder="مثلاً تسویه‌ی نسیه" />
        </Field>
        <div className="sheet-actions">
          {error && <span className="error" role="alert">{error}</span>}
          <button className="primary block" disabled={busy || uploading} aria-busy={busy}>{busy ? "در حال ثبت…" : "ثبت پرداخت"}</button>
        </div>
      </form>
    </BottomSheet>
  );
}

/* ───────── delivery with balance ───────── */

export function CreditSheet({ open, balanceRials, busy, onClose, onPay, onCredit }: {
  open: boolean; balanceRials: number; busy: boolean; onClose: () => void; onPay: () => void; onCredit: (dueIso: string | null) => void;
}) {
  const [due, setDue] = useState<number | null>(7);
  const options = [3, 7, 14, 30];
  const dueDate = (days: number) => {
    const d = new Date();
    d.setDate(d.getDate() + days);
    d.setHours(18, 0, 0, 0);
    return d;
  };
  return (
    <BottomSheet open={open} title="این پرونده مانده حساب دارد" onClose={onClose}>
      <p>مانده: <strong className="font-num">{toman(balanceRials)}</strong></p>
      <SheetOption label="اول پرداخت را ثبت کنم" tone="primary" onClick={onPay} disabled={busy} />
      <div className="field">
        <span className="label">یا تحویل به‌صورت نسیه؛ موعد پرداخت:</span>
        <div className="chips">
          {options.map((d) => (
            <button type="button" key={d} className={`chip-button${due === d ? " active" : ""}`} onClick={() => setDue(d)}>
              {formatNumber(d)} روز · {new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long" }).format(dueDate(d))}
            </button>
          ))}
          <button type="button" className={`chip-button${due === null ? " active" : ""}`} onClick={() => setDue(null)}>بدون موعد</button>
        </div>
      </div>
      <SheetOption label="تحویل به‌صورت نسیه" disabled={busy} onClick={() => onCredit(due === null ? null : dueDate(due).toISOString())} />
    </BottomSheet>
  );
}

/* ───────── receivables & catalog pages (under «بیشتر») ───────── */

type Receivable = { id: string; number: number; closedAt: string; creditDueAt: string | null; fullName: string | null; mobile: string; balanceRials: number };

export function ReceivablesView({ onOpenCase, onBack }: { onOpenCase: (id: string) => void; onBack: () => void }) {
  const [data, setData] = useState<{ totalRials: number; cases: Receivable[] } | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { api<{ totalRials: number; cases: Receivable[] }>("/api/v1/receivables").then(setData).catch((e) => setError(e instanceof ApiError ? e.message : "خطا")); }, []);
  const dateFmt = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long" });
  return (
    <section>
      <button className="link back" onClick={onBack}>→ گزارش‌ها</button>
      <h2>نسیه‌ها</h2>
      {error && <p className="error">{error}</p>}
      {data && (
        <>
          <div className="money-bar single"><div className="due"><span className="muted small">جمع طلب</span><strong className="font-num">{toman(data.totalRials)}</strong></div></div>
          {data.cases.length === 0 && <p className="empty muted">نسیه‌ای ندارید.</p>}
          <ul className="list">
            {data.cases.map((r) => {
              const overdue = r.creditDueAt && new Date(r.creditDueAt) < new Date();
              return (
                <li key={r.id}>
                  <button className="case-card" onClick={() => onOpenCase(r.id)}>
                    <span className="case-row-top">
                      <span className="case-row-title">{r.fullName ?? r.mobile}</span>
                      <strong className="font-num">{toman(r.balanceRials)}</strong>
                    </span>
                    <span className="muted small">
                      پرونده #{new Intl.NumberFormat("fa-IR", { useGrouping: false }).format(r.number)} · تحویل {dateFmt.format(new Date(r.closedAt))}
                    </span>
                    {r.creditDueAt && (
                      <span className={`alert-line ${overdue ? "danger" : "warn"}`}>{overdue ? "موعد پرداخت گذشته" : "موعد پرداخت"}: {dateFmt.format(new Date(r.creditDueAt))}</span>
                    )}
                  </button>
                </li>
              );
            })}
          </ul>
        </>
      )}
    </section>
  );
}

export function CatalogView({ onBack, canSeeCost }: { onBack: () => void; canSeeCost: boolean }) {
  const { notify } = useFeedback();
  const [rows, setRows] = useState<CatalogRow[]>([]);
  const [starter, setStarter] = useState<StdItem[] | null>(null);
  const [editing, setEditing] = useState<CatalogRow | "new" | null>(null);
  const [kind, setKind] = useState("part");
  const [tab, setTab] = useState<"part" | "labor">("part");
  const [history, setHistory] = useState<{ title: string; rows: PriceLogRow[] | null } | null>(null);
  const [title, setTitle] = useState("");
  const [brand, setBrand] = useState("");
  const [price, setPrice] = useState("");
  const [cost, setCost] = useState("");
  const [warranty, setWarranty] = useState(0);
  const [starterBusy, setStarterBusy] = useState<string | null>(null);

  async function showHistory(row: CatalogRow) {
    setHistory({ title: row.title, rows: null });
    try { setHistory({ title: row.title, rows: await api<PriceLogRow[]>(`/api/v1/catalog/${row.id}/history`) }); }
    catch { setHistory({ title: row.title, rows: [] }); }
  }

  const load = () => api<CatalogRow[]>("/api/v1/catalog?all=true").then(setRows).catch(() => {});
  const loadStarter = () => api<Standard>("/api/v1/catalog/standard?manage=true")
    .then((s) => setStarter(s.items)).catch(() => setStarter([]));
  useEffect(() => { load(); loadStarter(); }, []);

  function open(row: CatalogRow | "new") {
    setEditing(row);
    setKind(row === "new" ? tab : row.kind === "service" ? "labor" : row.kind);
    setTitle(row === "new" ? "" : row.title);
    setBrand(row === "new" ? "" : row.brand ?? "");
    setPrice(row === "new" ? "" : toTomanDigits(row.defaultPriceRials));
    setCost(row === "new" ? "" : toTomanDigits(row.defaultCostRials));
    setWarranty(row === "new" ? 0 : row.defaultWarrantyDays ?? 0);
  }

  const catalogCostError = canSeeCost && cost && price && toRials(cost) > toRials(price) ? "قیمت فروش نباید از قیمت خرید کمتر باشد." : null;

  async function save(e: FormEvent) {
    e.preventDefault();
    if (catalogCostError) return;
    const body: Record<string, unknown> = { kind, title, brand: brand.trim() || "", defaultPriceRials: toRials(price), defaultWarrantyDays: warranty };
    if (canSeeCost && cost) body.defaultCostRials = toRials(cost);
    try {
      if (editing === "new") await api("/api/v1/catalog", { body });
      else if (editing) await api(`/api/v1/catalog/${editing.id}`, { method: "PATCH", body });
      notify("ذخیره شد");
      setEditing(null);
      await load();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "خطا", "error");
    }
  }

  async function toggle(row: CatalogRow) {
    await api(`/api/v1/catalog/${row.id}`, { method: "PATCH", body: { isActive: !row.isActive } }).catch(() => {});
    notify(row.isActive ? "غیرفعال شد" : "فعال شد");
    await load();
  }

  async function toggleStarter(item: StdItem) {
    const enabled = item.enabled !== false;
    setStarterBusy(item.id);
    try {
      await api(`/api/v1/catalog/standard/${item.id}/visibility`, { method: "PUT", body: { enabled: !enabled } });
      notify(enabled ? "از پیشنهادها برداشته شد" : "دوباره در پیشنهادها هست");
      await loadStarter();
      await load();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "خطا", "error");
    } finally {
      setStarterBusy(null);
    }
  }

  const starterForTab = (starter ?? []).filter((r) => (r.kind === "service" ? "labor" : r.kind) === tab);
  // A starter row with no price yet (only switched on or off) belongs to the starter list, not here.
  const own = rows.filter((r) => (r.kind === "service" ? "labor" : r.kind) === tab && !(r.standardItemId && r.defaultPriceRials === 0));

  return (
    <section>
      <button className="link back" onClick={onBack}>→ تنظیمات</button>
      <div className="toolbar"><h2 style={{ margin: 0, flex: 1 }}>کالا و اجرت‌ها</h2><button className="primary" onClick={() => open("new")}>+ افزودن</button></div>
      <div className="segmented wide" role="tablist" aria-label="نوع قلم">
        {OFFERED_KINDS.map(([k, label]) => (
          <button type="button" key={k} role="tab" aria-selected={tab === k} className={tab === k ? "on" : ""} onClick={() => setTab(k as "part" | "labor")}>{label}</button>
        ))}
      </div>
      <section className="settings-group">
        <h3>قیمت‌های شما</h3>
        {own.length === 0 ? <p className="muted small">هنوز چیزی ثبت نشده است.</p> : (
          <div className="settings-list">
            {own.map((r) => (
              <div key={r.id} className={`settings-row static${r.isActive ? "" : " inactive"}`}>
                <button type="button" className="settings-row-text plain" onClick={() => open(r)}>
                  <span>{r.brand && !r.title.includes(r.brand) ? `${r.title} · ${r.brand}` : r.title}</span>
                  <span className="muted small font-num">{toman(r.defaultPriceRials)}</span>
                </button>
                <button type="button" className="link" onClick={() => showHistory(r)}>تاریخچه</button>
                <button type="button" className={`link${r.isActive ? " danger" : ""}`} onClick={() => toggle(r)}>{r.isActive ? "غیرفعال" : "فعال"}</button>
              </div>
            ))}
          </div>
        )}
      </section>
      <section className="settings-group">
        <h3>اقلام آماده</h3>
        {starter == null ? <Skeleton variant="lines" count={3} /> : starterForTab.length === 0 ? (
          <p className="muted small">برای خدمات شما قلم آماده‌ای نیست.</p>
        ) : [...new Set(starterForTab.map((s) => s.category))].map((category) => {
          const items = starterForTab.filter((s) => s.category === category);
          return (
            <details key={category} className="report-fold">
              <summary><strong>{category}</strong><span className="muted small">{formatNumber(items.filter((x) => x.enabled !== false).length)} از {formatNumber(items.length)}</span></summary>
              <div className="settings-list">
                {items.map((s) => (
                  <label key={s.id} className="setting-row">
                    <span><span>{s.title}</span>{s.priceRials != null && s.priceRials > 0 && <span className="muted small font-num">{toman(s.priceRials)}</span>}</span>
                    <input type="checkbox" role="switch" className="switch" checked={s.enabled !== false} disabled={starterBusy === s.id} onChange={() => { void toggleStarter(s); }} />
                  </label>
                ))}
              </div>
            </details>
          );
        })}
      </section>

      <BottomSheet open={!!editing} title={editing === "new" ? "قلم جدید" : "ویرایش قلم"} onClose={() => setEditing(null)}>
        <form onSubmit={save}>
          <div className="segmented wide" role="radiogroup" aria-label="نوع">
            {OFFERED_KINDS.map(([k, label]) => (
              <button type="button" key={k} role="radio" aria-checked={kind === k} className={kind === k ? "on" : ""} onClick={() => setKind(k)}>{label}</button>
            ))}
          </div>
          <Field label="عنوان"><input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={120} required /></Field>
          <Field label="برند (اختیاری)"><input value={brand} onChange={(e) => setBrand(e.target.value)} maxLength={40} placeholder="مثلاً ایرانول" /></Field>
          {canSeeCost && <Field label="قیمت خرید"><NumberInput value={cost} onChange={setCost} max={11} suffix="تومان" /></Field>}
          <Field label="قیمت فروش" error={catalogCostError}><NumberInput value={price} onChange={setPrice} max={11} suffix="تومان" /></Field>
          <div className="chips">
            {WARRANTY_OPTIONS.map((d) => (
              <button type="button" key={d} className={`chip-button${warranty === d ? " active" : ""}`} onClick={() => setWarranty(d)}>
                {d === 0 ? "بدون ضمانت" : `${formatNumber(d)} روز ضمانت`}
              </button>
            ))}
          </div>
          <div className="sheet-actions"><button className="primary block">ذخیره</button></div>
        </form>
      </BottomSheet>
      <BottomSheet open={!!history} title={history ? `تاریخچه‌ی ${history.title}` : "تاریخچه"} onClose={() => setHistory(null)}>
        {history && (!history.rows ? <Skeleton variant="lines" count={4} /> : <PriceHistory rows={history.rows} canSeeCost={canSeeCost} />)}
      </BottomSheet>
    </section>
  );
}

type PriceLogRow = { id: string; source: string; quantity: number | null; priceRials: number; costRials: number | null; recordedAt: string; caseId: string | null; caseNumber: number | null };
const PRICE_SOURCE: Record<string, string> = { sale: "فروش در پرونده", sale_edit: "اصلاح قیمت در پرونده", catalog: "ثبت یا ویرایش قیمت" };
const logDate = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long", year: "numeric", hour: "2-digit", minute: "2-digit" });

/** Every time this item was bought and sold, newest first; nothing in it is ever removed. Purchase price and profit are the owner's alone. */
function PriceHistory({ rows, canSeeCost }: { rows: PriceLogRow[]; canSeeCost: boolean }) {
  if (rows.length === 0) return <p className="muted small">هنوز خرید یا فروشی برای این قلم ثبت نشده است.</p>;
  return (
    <>
      <p className="muted small">این فهرست دائمی است؛ با تغییر قیمت‌ها چیزی از آن پاک نمی‌شود.</p>
      <ul className="plain-list price-history">
        {rows.map((r) => (
          <li key={r.id} className="stack">
            <div className="row-between"><strong>{PRICE_SOURCE[r.source] ?? r.source}</strong><span className="muted small">{logDate.format(new Date(r.recordedAt))}</span></div>
            <div className="row-between small">
              <span>{r.caseNumber != null && <bdi dir="ltr" className="font-num">CASE-{r.caseNumber}</bdi>}{r.quantity != null && <span className="font-num"> · تعداد {formatNumber(r.quantity)}</span>}</span>
              <span className="font-num">
                {canSeeCost && r.costRials != null && <>خرید {formatNumber(Math.round(r.costRials / 10))} · </>}فروش {formatNumber(Math.round(r.priceRials / 10))} تومان
                {canSeeCost && r.costRials != null && <> · سود {formatNumber(Math.round((r.priceRials - r.costRials) / 10))}</>}
              </span>
            </div>
          </li>
        ))}
      </ul>
    </>
  );
}
