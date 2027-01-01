import { CustomerSource, NewBadge, SourceChips, lookupCustomer, type CustomerFull } from "./intakeParts";
import { useEffect, useState, type ReactNode } from "react";
import { api, ApiError } from "./api";
import { Skeleton } from "./design";
import { useFeedback } from "./feedback";
import { ROLE_NAMES } from "./labels";
import { MotoPlateInput, PlateInput, PlateView, emptyMotoPlate, emptyPlate } from "./plate";
import { CATALOG_SERVICES, quickServiceKeysFor, type IntakeMode } from "./serviceCatalog";
import { BottomSheet, SelectField, SelectSheet } from "./sheet";
import { Combobox, Field, MobileInput, NumberInput, formatNumber } from "./ui";
import {
  VEHICLE_CATALOG, VEHICLE_KINDS, formatMotoPlate, formatPlate,
  type MotoPlateParts, type PlateParts, type VehicleKind,
} from "./vehicles";

type PlateHit = { asset: { id: string; title: string; identifier: string; kind?: string }; customer: { id: string; fullName: string | null; mobile: string } };
type Assignable = { id: string; name: string; role: string };
type CatalogRow = { id: string; kind: string; title: string; brand?: string | null; defaultPriceRials: number; isActive?: boolean; standardItemId?: string | null };
/** catalogItemId is "std:<id>" for a starter item the shop has not used yet. */
type PartLine = { catalogItemId: string; title: string; qty: string; priceToman: string };
const STD = "std:";
type Labor = { toman: string; touched: boolean };

const serviceByKey = Object.fromEntries(CATALOG_SERVICES.map((s) => [s.key, s]));
const KINDS = new Set(VEHICLE_KINDS.map((k) => k.key));
const METHODS = [
  { value: "cash", label: "نقد" },
  { value: "card", label: "کارت‌خوان" },
  { value: "transfer", label: "کارت به کارت", hint: "اگر رسید الزامی باشد، ثبت سریع این روش را نمی‌پذیرد" },
  { value: "other", label: "سایر" },
];

/** Shop catalog titles that mean the same labor as a quick service. Exact match only. */
const LABOR_TITLES: Record<string, string[]> = {
  "oil.engine": ["روغن موتور", "تعویض روغن", "تعویض روغن و فیلتر"],
  "oil.gearbox": ["روغن گیربکس", "تعویض روغن گیربکس"],
  "oil.filters": ["فیلترها", "فیلتر روغن"],
  "oil.periodic": ["بازدید و سرویس دوره‌ای", "سرویس دوره‌ای"],
  "elec.battery": ["تست/تعویض باتری", "تعویض باتری"],
  "tire.replace": ["تعویض لاستیک"],
  "tire.puncture": ["پنچرگیری"],
  "tire.balance": ["بالانس"],
  "tire.alignment": ["میزان فرمان"],
  "tire.rim": ["رینگ"],
};

const ICONS = {
  phone: "M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1 1 .4 1.9.7 2.8a2 2 0 0 1-.5 2.1L8 9.9a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.8.7a2 2 0 0 1 1.7 2z",
  vehicle: "M5 17h14M5 17a2 2 0 1 0 4 0M15 17a2 2 0 1 0 4 0M3 17V11l2-5h14l2 5v6M3 11h18",
  list: "M9 11l3 3L22 4M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11",
  gauge: "M12 14l4-4M3.3 17a9 9 0 1 1 17.4 0",
  user: "M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
};

function Section({ icon, title, children }: { icon: keyof typeof ICONS; title: string; children: ReactNode }) {
  return (
    <section className="intake-section">
      <header>
        <span className="section-icon" aria-hidden="true">
          <svg viewBox="0 0 24 24" width="18" height="18"><path d={ICONS[icon]} /></svg>
        </span>
        <h3>{title}</h3>
      </header>
      {children}
    </section>
  );
}

function Plus() {
  return (
    <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 5v14M5 12h14" /></svg>
  );
}

function defaultKind(kinds: { key: VehicleKind }[]): VehicleKind | null {
  return kinds.length === 1 ? kinds[0].key : null;
}

function tomanOf(rials: number) {
  return Math.round(rials / 10);
}

function rialsOf(tomanDigits: string) {
  return tomanDigits ? Number(tomanDigits) * 10 : 0;
}

export function intakeActionLabel(mode: IntakeMode, sole: boolean): string {
  if (mode === "quick") return "ثبت سریع";
  return sole ? "پذیرش جدید" : "پذیرش کامل";
}

/** Home and the case list: the main intake, and the other one when the shop has both. */
export function IntakeLaunchButtons({ intake, draft = false, tour = false, onStart }: {
  intake: { primary: IntakeMode; secondary?: IntakeMode };
  /** An unfinished full intake is waiting; the main button continues that. */
  draft?: boolean;
  tour?: boolean;
  onStart: (mode: IntakeMode) => void;
}) {
  const mainMode: IntakeMode = draft ? "full" : intake.primary;
  const mainLabel = draft ? "ادامه‌ی پذیرش" : intakeActionLabel(intake.primary, !intake.secondary);
  const alt: IntakeMode | undefined = draft
    ? (intake.primary === "quick" || intake.secondary === "quick" ? "quick" : undefined)
    : intake.secondary;
  const primary = (
    <button type="button" className="primary-action" data-tour={tour ? "new-case" : undefined} onClick={() => onStart(mainMode)}>
      <Plus />{mainLabel}
    </button>
  );
  if (!alt) return primary;
  return (
    <div className="intake-launch">
      {primary}
      <button type="button" className="alt-action" onClick={() => onStart(alt)}>
        {intakeActionLabel(alt, false)}
      </button>
    </div>
  );
}

function matchSelf(rows: Assignable[], name: string | null, mobile: string): string {
  const byMobile = rows.filter((s) => s.name === mobile);
  if (byMobile.length === 1) return byMobile[0].id;
  if (name) {
    const byName = rows.filter((s) => s.name === name);
    if (byName.length === 1) return byName[0].id;
  }
  return "";
}

async function laborTomanFor(key: string): Promise<string> {
  const titles = LABOR_TITLES[key] ?? [serviceByKey[key]?.titleFa].filter((t): t is string => !!t);
  for (const title of titles) {
    try {
      const rows = await api<CatalogRow[]>(`/api/v1/catalog?q=${encodeURIComponent(title)}`);
      const hit = rows.find((r) => r.kind !== "part" && r.isActive !== false && r.title.trim() === title && r.defaultPriceRials > 0);
      if (hit) return String(tomanOf(hit.defaultPriceRials));
    } catch {
      return "";
    }
  }
  return "";
}

export function QuickCaseView({
  canAssign, canPay, vehicleKinds, offeredServiceKeys, selfName, selfMobile,
  onCreated, onCancel, onOpenFull, onOpenStaff,
}: {
  canAssign: boolean;
  canPay: boolean;
  vehicleKinds: string[];
  offeredServiceKeys?: string[] | null;
  selfName: string | null;
  selfMobile: string;
  onCreated: (id: string) => void;
  onCancel: () => void;
  onOpenFull: (mobile: string) => void;
  onOpenStaff: () => void;
}) {
  const kinds = VEHICLE_KINDS.filter((k) => vehicleKinds.includes(k.key));
  const { notify } = useFeedback();
  const [mobile, setMobile] = useState("");
  const [customer, setCustomer] = useState<CustomerFull | null>(null);
  const [lookedUp, setLookedUp] = useState(false);
  const [customerName, setCustomerName] = useState("");
  const [wantAssetId, setWantAssetId] = useState<string | null>(null);
  const [assetId, setAssetId] = useState<string | "new">("new");
  const [kind, setKind] = useState<VehicleKind | null>(() => defaultKind(kinds));
  const [brand, setBrand] = useState("");
  const [model, setModel] = useState("");
  const [plate, setPlate] = useState<PlateParts>(emptyPlate());
  const [motoPlate, setMotoPlate] = useState<MotoPlateParts>(emptyMotoPlate());
  const [plateOwner, setPlateOwner] = useState<PlateHit | null>(null);
  const [serviceKeys, setServiceKeys] = useState<string[]>([]);
  const [labor, setLabor] = useState<Record<string, Labor>>({});
  const [parts, setParts] = useState<PartLine[]>([]);
  const [pickParts, setPickParts] = useState(false);
  const [odometer, setOdometer] = useState("");
  const [assigneeId, setAssigneeId] = useState("");
  const [staff, setStaff] = useState<Assignable[] | null>(null);
  const [pickAssignee, setPickAssignee] = useState(false);
  const [source, setSource] = useState("");
  const [payToman, setPayToman] = useState("");
  const [method, setMethod] = useState("");
  const [pickMethod, setPickMethod] = useState(false);
  const [allowCredit, setAllowCredit] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [intent, setIntent] = useState<"deliver" | "save" | null>(null);

  useEffect(() => {
    setCustomer(null);
    setLookedUp(false);
    setAssetId("new");
    if (mobile.length !== 11) return;
    let alive = true;
    lookupCustomer(mobile)
      .then((found) => {
        if (!found || !alive) return;
        setCustomer(found);
        const wanted = found.assets.find((a) => a.id === wantAssetId);
        if (wanted) setAssetId(wanted.id);
        else if (found.assets.length > 0) setAssetId(found.assets[found.assets.length - 1].id);
      })
      .catch(() => {})
      .finally(() => { if (alive) setLookedUp(true); });
    return () => { alive = false; };
    // wantAssetId is set in the same tap as the mobile that starts this lookup.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mobile]);

  const newVehicle = assetId === "new";
  const asset = newVehicle ? null : customer?.assets.find((a) => a.id === assetId) ?? null;
  const assetKind = asset?.kind && KINDS.has(asset.kind as VehicleKind) ? asset.kind as VehicleKind : null;
  const shopMotoOnly = kinds.length === 1 && kinds[0].key === "motorcycle";
  const vehicleKind = newVehicle ? kind : assetKind;
  const isMoto = vehicleKind === "motorcycle" || shopMotoOnly || asset?.kind === "motorcycle";
  const plateId = isMoto ? formatMotoPlate(motoPlate) : formatPlate(plate);
  const plateStarted = isMoto ? !!(motoPlate.top || motoPlate.bottom) : !!(plate.two || plate.letter || plate.three || plate.region);
  const offeredKeys = (newVehicle && !kind) ? [] : quickServiceKeysFor(offeredServiceKeys, vehicleKind);

  useEffect(() => {
    setServiceKeys((prev) => prev.filter((k) => offeredKeys.includes(k)));
  }, [offeredKeys.join("|")]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    setPlateOwner(null);
    if (!newVehicle || !plateId) return;
    let alive = true;
    api<PlateHit>(`/api/v1/assets/lookup?identifier=${encodeURIComponent(plateId)}`)
      .then((hit) => { if (alive) setPlateOwner(hit); })
      .catch(() => {});
    return () => { alive = false; };
  }, [newVehicle, plateId]);

  useEffect(() => {
    if (!canAssign) return;
    let alive = true;
    api<Assignable[]>("/api/v1/staff/assignable")
      .then((rows) => {
        if (!alive) return;
        setStaff(rows);
        setAssigneeId((prev) => prev || matchSelf(rows, selfName, selfMobile));
      })
      .catch(() => { if (alive) setStaff([]); });
    return () => { alive = false; };
  }, [canAssign, selfName, selfMobile]);

  const catalog = kind ? VEHICLE_CATALOG[kind] : {};
  const brands = [...Object.keys(catalog).filter((b) => b !== "سایر"), "سایر"];
  const models = (catalog[brand.trim()] ?? []).map((m) => m[0]);

  function pickKind(k: VehicleKind) {
    setKind(k);
    setBrand("");
    setModel("");
    setErrors((e) => ({ ...e, vehicle: "", plate: "" }));
  }

  function toggleService(key: string) {
    setErrors((e) => ({ ...e, serviceKeys: "" }));
    setServiceKeys((prev) => (prev.includes(key) ? prev.filter((k) => k !== key) : [...prev, key]));
    if (labor[key]?.toman || labor[key]?.touched) return;
    void laborTomanFor(key).then((toman) => {
      if (!toman) return;
      setLabor((prev) => {
        const cur = prev[key];
        if (cur?.touched || cur?.toman) return prev;
        return { ...prev, [key]: { toman, touched: false } };
      });
    });
  }

  const laborRials = serviceKeys.reduce((sum, key) => sum + rialsOf(labor[key]?.toman ?? ""), 0);
  const partsRials = parts.reduce((sum, p) => sum + (Number(p.qty) || 0) * rialsOf(p.priceToman), 0);
  const totalRials = laborRials + partsRials;
  const payRials = canPay ? rialsOf(payToman) : 0;
  const balanceRials = Math.max(0, totalRials - payRials);
  const busy = intent !== null;

  function validate(deliver: boolean): Record<string, string> {
    const local: Record<string, string> = {};
    if (mobile.length !== 11) local.mobile = "شماره همراه باید ۱۱ رقم باشد.";
    if (newVehicle && !kind) local.vehicle = kinds.length > 1 ? "نوع وسیله را انتخاب کنید." : "در تنظیمات کسب‌وکار یک نوع وسیله را فعال کنید.";
    else if (newVehicle && !(brand.trim() && model.trim())) local.vehicle = "برند و مدل را انتخاب کنید.";
    else if (newVehicle && `${brand.trim()} ${model.trim()}`.length > 120) local.vehicle = "برند و مدل روی هم حداکثر ۱۲۰ حرف.";
    if (!newVehicle && !asset) local.vehicle = "وسیله را انتخاب کنید.";
    if (plateStarted && !plateId) local.plate = "پلاک کامل نیست.";
    if (plateOwner && plateOwner.customer.mobile !== mobile) local.plate = "این پلاک برای مشتری دیگری ثبت شده است.";
    if (serviceKeys.length === 0) local.serviceKeys = offeredKeys.length === 0
      ? "برای این وسیله خدمت سریعی فعال نیست."
      : "حداقل یک خدمت انتخاب کنید.";
    if (odometer && (Number(odometer) < 0 || Number(odometer) > 2_000_000)) local.odometerKm = "کیلومتر نامعتبر است.";
    if (parts.some((p) => !(Number(p.qty) > 0))) local.items = "تعداد هر کالا را بنویسید.";
    if (canPay && payToman && !method) local.payment = "روش پرداخت را انتخاب کنید.";
    if (canPay && payRials > totalRials) local.payment = "مبلغ از جمع قابل پرداخت بیشتر است.";
    if (deliver && balanceRials > 0 && !allowCredit) local.allowCredit = "مانده دارید. برای تحویل، نسیه را تأیید کنید یا مبلغ را کامل بگیرید.";
    return local;
  }

  async function submit(deliver: boolean) {
    if (busy) return;
    const local = validate(deliver);
    if (Object.keys(local).length) {
      setErrors(local);
      requestAnimationFrame(() => document.querySelector(".intake .error")?.scrollIntoView({ block: "center" }));
      return;
    }
    setIntent(deliver ? "deliver" : "save");
    setErrors({});
    const idempotencyKey = crypto.randomUUID();
    const attributes: Record<string, string> = {};
    if (brand.trim()) attributes.brand = brand.trim();
    if (model.trim()) attributes.model = model.trim();
    const amounts = serviceKeys
      .filter((key) => rialsOf(labor[key]?.toman ?? "") > 0)
      .map((key) => ({ key, laborRials: rialsOf(labor[key]?.toman ?? "") }));
    try {
      // A new customer's source is saved with the customer, before the case (409: registered meanwhile).
      if (!customer && source) {
        await api("/api/v1/customers", { body: { mobile, fullName: customerName.trim() || undefined, acquisitionSource: source } })
          .catch((e) => { if (!(e instanceof ApiError && e.status === 409)) throw e; });
      }
      const created = await api<{ id: string; smsNotice?: string | null }>("/api/v1/cases/quick", {
        body: {
          mobile,
          customerName: customer?.fullName ? undefined : customerName.trim() || undefined,
          assetId: newVehicle ? undefined : assetId,
          newAsset: newVehicle && kind
            ? { title: `${brand.trim()} ${model.trim()}`, identifier: plateId || undefined, kind, attributes }
            : undefined,
          serviceKeys,
          items: parts.length
            ? parts.map((p) => ({
              ...(p.catalogItemId.startsWith(STD) ? { standardItemId: p.catalogItemId.slice(STD.length) } : { catalogItemId: p.catalogItemId }),
              qty: Number(p.qty),
              unitPriceRials: p.priceToman ? rialsOf(p.priceToman) : undefined,
            }))
            : undefined,
          serviceAmounts: amounts.length ? amounts : undefined,
          odometerKm: odometer ? Number(odometer) : undefined,
          assigneeId: assigneeId || undefined,
          deliver,
          payment: canPay && payRials > 0 ? { amountRials: payRials, method } : undefined,
          allowCredit: deliver && allowCredit ? true : undefined,
          idempotencyKey,
        },
      });
      if (created.smsNotice) notify(created.smsNotice, "error");
      else notify(deliver ? "ثبت شد و تحویل داده شد" : "پرونده ثبت شد");
      onCreated(created.id);
    } catch (err) {
      if (err instanceof ApiError && err.body?.code === "balance_due") {
        setErrors({ allowCredit: "مانده دارید. برای تحویل، نسیه را تأیید کنید یا مبلغ را کامل بگیرید." });
      } else if (err instanceof ApiError) {
        const f = Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k === "assigneeId" ? "assignee" : k, v[0]]));
        setErrors(Object.keys(f).length ? f : { form: err.message });
      } else setErrors({ form: "خطا در ارتباط با سرور" });
      requestAnimationFrame(() => document.querySelector(".intake .error")?.scrollIntoView({ block: "center" }));
    } finally {
      setIntent(null);
    }
  }

  const sameOwner = plateOwner && plateOwner.customer.mobile === mobile;

  return (
    <form className="intake" onSubmit={(e) => { e.preventDefault(); void submit(true); }} noValidate>
      <div className="intake-title">
        <h2>ثبت سریع</h2>
        <button type="button" className="icon-button" onClick={onCancel} aria-label="بستن">✕</button>
      </div>
      <p className="hint">روغن، لاستیک یا باتری، در یک صفحه. اگر کار بزرگ‌تر است، <button type="button" className="link" onClick={() => onOpenFull(mobile)}>پذیرش کامل</button>.</p>

      <Section icon="phone" title="شماره همراه مشتری">
        <Field label="موبایل" error={errors.mobile}>
          <MobileInput value={mobile} onChange={(v) => { setWantAssetId(null); setMobile(v); }} autoFocus />
        </Field>
        {mobile.length === 11 && !lookedUp && <Skeleton variant="lines" count={2} label="در حال جستجوی مشتری" />}
        {customer && (
          <p className="customer-found">
            <span className="badge good">مشتری قبلی</span>
            <strong>{customer.fullName ?? "بدون نام"}</strong>
            <span className="muted small">{customer.assets.length > 0 ? `${formatNumber(customer.assets.length)} وسیله ثبت‌شده` : ""}</span>
          </p>
        )}
        {customer && (
          <CustomerSource customerId={customer.id} value={customer.acquisitionSource}
            onSaved={(v) => setCustomer((c) => c && { ...c, acquisitionSource: v })} />
        )}
        {!customer && lookedUp && mobile.length === 11 && (
          <>
            <p><NewBadge /></p>
            <Field label="نام مشتری (اختیاری)" error={errors.customerName}>
              <input placeholder="نام و نام خانوادگی" value={customerName} onChange={(e) => setCustomerName(e.target.value)} maxLength={120} aria-label="نام مشتری" />
            </Field>
            <div className="field">
              <span className="label">چطور با ما آشنا شد؟ (اختیاری)</span>
              <SourceChips value={source} onChange={setSource} />
            </div>
          </>
        )}
      </Section>

      <Section icon="vehicle" title="وسیله">
        {customer && customer.assets.length > 0 && (
          <div className="chips">
            {customer.assets.map((a) => (
              <button type="button" key={a.id} className={`chip-button${assetId === a.id ? " active" : ""}`}
                onClick={() => { setAssetId(a.id); if (a.kind && KINDS.has(a.kind as VehicleKind)) setKind(a.kind as VehicleKind); }}>
                {a.title}{a.identifier ? <> · <PlateView identifier={a.identifier} /></> : ""}
              </button>
            ))}
            <button type="button" className={`chip-button${newVehicle ? " active" : ""}`}
              onClick={() => { setAssetId("new"); setKind(defaultKind(kinds)); }}>+ وسیله دیگر</button>
          </div>
        )}
        {newVehicle && (
          <>
            {kinds.length > 1 && (
              <div className="field">
                <span className="label">نوع وسیله</span>
                <div className="kinds" role="radiogroup" aria-label="نوع وسیله">
                  {kinds.map((k) => (
                    <button type="button" key={k.key} role="radio" aria-checked={kind === k.key}
                      className={`kind${kind === k.key ? " on" : ""}`} onClick={() => pickKind(k.key)}>
                      <svg viewBox="0 0 24 24" width="26" height="26" aria-hidden="true"><path d={k.icon} /></svg>
                      <span>{k.label}</span>
                    </button>
                  ))}
                </div>
              </div>
            )}
            {kind && (
              <div className="grid-2">
                <Field label="برند">
                  <Combobox label="برند" value={brand} options={brands} placeholder="جستجوی برند یا تایپ آزاد"
                    onChange={(v) => { setBrand(v); setModel(""); setErrors((e) => ({ ...e, vehicle: "" })); }} />
                </Field>
                <Field label="مدل">
                  <Combobox label="مدل" value={model} options={models} placeholder={brand.trim() ? "جستجوی مدل یا تایپ آزاد" : "اول برند"}
                    disabled={!brand.trim()} onChange={(v) => { setModel(v); setErrors((e) => ({ ...e, vehicle: "" })); }} />
                </Field>
              </div>
            )}
            {kinds.length === 0 && <p className="hint">در تنظیمات کسب‌وکار حداقل یک نوع وسیله را فعال کنید.</p>}
            {kind && (
              <div className="field">
                <span className="label">پلاک <span className="muted small">(اختیاری)</span></span>
                {isMoto
                  ? <MotoPlateInput value={motoPlate} onChange={setMotoPlate} invalid={!!errors.plate} />
                  : <PlateInput value={plate} onChange={setPlate} invalid={!!errors.plate} />}
                {errors.plate && <span className="error" role="alert">{errors.plate}</span>}
                {plateOwner && (sameOwner ? (
                  <div className="notice good">
                    این وسیله قبلاً برای همین مشتری ثبت شده.
                    <button type="button" className="link" onClick={() => setAssetId(plateOwner.asset.id)}>انتخاب «{plateOwner.asset.title}»</button>
                  </div>
                ) : (
                  <div className="notice warn">
                    این پلاک برای «{plateOwner.customer.fullName ?? plateOwner.customer.mobile}» ثبت شده است.
                    <button type="button" className="link" onClick={() => { setWantAssetId(plateOwner.asset.id); setMobile(plateOwner.customer.mobile); }}>
                      پذیرش برای همان مشتری
                    </button>
                  </div>
                ))}
              </div>
            )}
            {errors.vehicle && <span className="error" role="alert">{errors.vehicle}</span>}
          </>
        )}
      </Section>

      <Section icon="list" title="خدمات">
        {newVehicle && !kind ? (
          <p className="hint">اول نوع وسیله را مشخص کنید تا خدمات همان نوع بیاید.</p>
        ) : offeredKeys.length === 0 ? (
          <p className="hint">برای این وسیله خدمت سریع فعالی نیست. از پذیرش کامل استفاده کنید.</p>
        ) : (
          <div className="quick-services" role="group" aria-label="خدمات سریع">
            {offeredKeys.map((key) => (
              <button type="button" key={key} aria-pressed={serviceKeys.includes(key)}
                className={`chip-button${serviceKeys.includes(key) ? " active" : ""}`}
                onClick={() => toggleService(key)}>
                {serviceByKey[key]?.titleFa ?? key}
              </button>
            ))}
          </div>
        )}
        {errors.serviceKeys && <span className="error" role="alert">{errors.serviceKeys}</span>}
      </Section>

      <Section icon="list" title="قطعه و کالا (اختیاری)">
        {parts.map((p) => (
          <div key={p.catalogItemId} className="quick-part">
            <div className="quick-part-head">
              <strong>{p.title}</strong>
              <button type="button" className="link danger" onClick={() => setParts((rows) => rows.filter((x) => x.catalogItemId !== p.catalogItemId))}>حذف</button>
            </div>
            <div className="grid-2">
              <Field label="تعداد">
                <NumberInput value={p.qty} onChange={(v) => setParts((rows) => rows.map((x) => x.catalogItemId === p.catalogItemId ? { ...x, qty: v } : x))} max={4} />
              </Field>
              <Field label="فروش هر عدد">
                <NumberInput value={p.priceToman} onChange={(v) => setParts((rows) => rows.map((x) => x.catalogItemId === p.catalogItemId ? { ...x, priceToman: v } : x))} max={11} suffix="تومان" />
              </Field>
            </div>
          </div>
        ))}
        {errors.items && <span className="error" role="alert">{errors.items}</span>}
        <button type="button" className="secondary block" onClick={() => setPickParts(true)}>افزودن از فهرست قیمت</button>
        <PartSheet open={pickParts} vehicleKind={kind || undefined} taken={new Set(parts.map((p) => p.catalogItemId))}
          onClose={() => setPickParts(false)}
          onAdd={(lines) => { setParts((prev) => [...prev, ...lines.filter((l) => !prev.some((p) => p.catalogItemId === l.catalogItemId))]); setPickParts(false); }} />
      </Section>

      <Section icon="gauge" title="مبلغ خدمات">
        {serviceKeys.length === 0 ? (
          <p className="hint">با انتخاب خدمت، اگر در فهرست قیمت اجرت داشته باشد خودش می‌آید و قابل تغییر است.</p>
        ) : serviceKeys.map((key) => (
          <Field key={key} label={`اجرت ${serviceByKey[key]?.titleFa ?? key}`}>
            <NumberInput value={labor[key]?.toman ?? ""} max={11} suffix="تومان"
              onChange={(v) => setLabor((prev) => ({ ...prev, [key]: { toman: v, touched: true } }))} />
          </Field>
        ))}
        <Field label="کیلومتر کارکرد (اختیاری)" error={errors.odometerKm}>
          <NumberInput value={odometer} onChange={setOdometer} max={7} suffix="کیلومتر" />
        </Field>
      </Section>

      <Section icon="user" title="انجام‌دهنده">
        {canAssign ? (
          <>
            <SelectField
              label={staff?.find((s) => s.id === assigneeId)?.name || (!assigneeId ? (selfName || "خودم") : undefined)}
              placeholder={staff === null ? "در حال بارگذاری…" : "خودم"}
              invalid={!!errors.assignee}
              onOpen={() => setPickAssignee(true)} />
            <SelectSheet open={pickAssignee} title="انجام‌دهنده" value={assigneeId || null} noneLabel="خودم"
              items={(staff ?? []).map((s) => ({ value: s.id, label: s.name, group: ROLE_NAMES[s.role] ?? s.role }))}
              onClose={() => setPickAssignee(false)}
              onSelect={(v) => { setAssigneeId(v ?? ""); setPickAssignee(false); setErrors((e) => ({ ...e, assignee: "" })); }} />
            {errors.assignee && <span className="error" role="alert">{errors.assignee}</span>}
            {staff && staff.filter((s) => s.role !== "owner").length === 0 && (
              <p className="hint">هنوز همکاری ثبت نکرده‌اید. <button type="button" className="link" onClick={onOpenStaff}>افزودن همکار</button></p>
            )}
          </>
        ) : (
          <p>این کار به <strong>{selfName || "خودتان"}</strong> سپرده می‌شود.</p>
        )}
      </Section>

      <Section icon="gauge" title="پرداخت">
        {canPay ? (
          <>
            <Field label="مبلغ دریافتی (اختیاری)" error={errors.payment}>
              <NumberInput value={payToman} onChange={setPayToman} max={11} suffix="تومان" />
            </Field>
            <Field label="روش پرداخت">
              <SelectField label={METHODS.find((m) => m.value === method)?.label} placeholder={payToman ? "انتخاب روش" : "اگر مبلغی گرفتید"} onOpen={() => setPickMethod(true)} />
            </Field>
            <SelectSheet open={pickMethod} title="روش پرداخت" value={method || null}
              items={METHODS} onClose={() => setPickMethod(false)}
              onSelect={(v) => { setMethod(v ?? ""); setPickMethod(false); setErrors((e) => ({ ...e, payment: "" })); }} />
            {payRials > 0 && balanceRials > 0 && (
              <p className="hint">بعد از این پرداخت {formatNumber(tomanOf(balanceRials))} تومان می‌ماند.</p>
            )}
          </>
        ) : (
          <p className="hint">ثبت پرداخت برای نقش شما نیست. برای تحویل با مانده، نسیه را تأیید کنید.</p>
        )}
        {totalRials > 0 && (
          <label className="check">
            <input type="checkbox" checked={allowCredit} onChange={(e) => { setAllowCredit(e.target.checked); setErrors((er) => ({ ...er, allowCredit: "" })); }} />
            <span>نسیه — فقط با «ثبت و تحویل»، بقیه بماند</span>
          </label>
        )}
        {errors.allowCredit && <span className="error" role="alert">{errors.allowCredit}</span>}
      </Section>

      {errors.form && <p className="error" role="alert">{errors.form}</p>}
      <div className="intake-footer">
        <p className="quick-total">
          <span>
            اجرت <span className="font-num">{formatNumber(tomanOf(laborRials))}</span>
            {partsRials > 0 && <> · کالا <span className="font-num">{formatNumber(tomanOf(partsRials))}</span></>}
          </span>
          <strong className="font-num">{formatNumber(tomanOf(totalRials))} تومان</strong>
        </p>
        <button type="submit" className="primary block big" disabled={busy} aria-busy={intent === "deliver"}>
          {intent === "deliver" ? "در حال ثبت و تحویل…" : "ثبت و تحویل"}
        </button>
        <button type="button" className="secondary block" disabled={busy} aria-busy={intent === "save"} onClick={() => void submit(false)}>
          {intent === "save" ? "در حال ثبت…" : "ثبت"}
        </button>
      </div>
    </form>
  );
}

type StarterItem = { id: string; kind: string; title: string; brand?: string | null; priceRials: number | null };

/** The shop's own parts first, then the starter parts for this vehicle that it has not used yet; no name twice. */
async function loadParts(term: string, vehicleKind: string | undefined, taken: Set<string>): Promise<CatalogRow[]> {
  const params = new URLSearchParams({ kind: "part" });
  if (term) params.set("q", term);
  const [own, std] = await Promise.all([
    api<CatalogRow[]>(`/api/v1/catalog?${params}`),
    api<{ items: StarterItem[] }>(`/api/v1/catalog/standard${vehicleKind ? `?vehicleKind=${vehicleKind}` : ""}`).catch(() => ({ items: [] })),
  ]);
  const active = own.filter((r) => r.isActive !== false).sort((a, b) => Number(taken.has(b.id)) - Number(taken.has(a.id)));
  const linked = new Set(own.map((r) => r.standardItemId));
  const starters: CatalogRow[] = std.items
    .filter((i) => i.kind === "part" && !linked.has(i.id) && (!term || `${i.title} ${i.brand ?? ""}`.includes(term)))
    .map((i) => ({ id: STD + i.id, kind: i.kind, title: i.title, brand: i.brand, defaultPriceRials: i.priceRials ?? 0, isActive: true }));
  const seen = new Set<string>();
  return [...active, ...starters].filter((r) => {
    const name = partName(r).replace(/[\s‌]/g, "");
    if (seen.has(name)) return false;
    seen.add(name);
    return true;
  });
}

const partName = (r: { title: string; brand?: string | null }) => (r.brand && !r.title.includes(r.brand) ? `${r.title} · ${r.brand}` : r.title);

function PartSheet({ open, vehicleKind, taken, onClose, onAdd }: {
  open: boolean;
  vehicleKind?: string;
  taken: Set<string>;
  onClose: () => void;
  onAdd: (lines: PartLine[]) => void;
}) {
  const [q, setQ] = useState("");
  const [rows, setRows] = useState<CatalogRow[] | null>(null);
  const [picked, setPicked] = useState<Record<string, { title: string; qty: string; price: string }>>({});
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!open) { setQ(""); setPicked({}); setError(null); setRows(null); return; }
    const term = q.trim();
    const t = setTimeout(() => {
      setRows(null);
      loadParts(term, vehicleKind, taken).then(setRows).catch(() => setRows([]));
    }, term ? 200 : 0);
    return () => clearTimeout(t);
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, q, vehicleKind]);

  function toggle(row: CatalogRow) {
    if (taken.has(row.id)) return;
    setError(null);
    setPicked((prev) => {
      if (prev[row.id]) {
        const next = { ...prev };
        delete next[row.id];
        return next;
      }
      if (Object.keys(prev).length >= 30) { setError("حداکثر ۳۰ قلم."); return prev; }
      return { ...prev, [row.id]: { title: partName(row), qty: "1", price: row.defaultPriceRials ? String(tomanOf(row.defaultPriceRials)) : "" } };
    });
  }

  const selected = Object.entries(picked);

  return (
    <BottomSheet open={open} title="افزودن از فهرست قیمت" onClose={onClose} footer={(
      <>
        {error && <span className="error" role="alert">{error}</span>}
        <button type="button" className="primary block" disabled={selected.length === 0} onClick={() => {
          if (selected.some(([, r]) => !(Number(r.qty) > 0))) { setError("تعداد هر ردیف را بنویسید."); return; }
          onAdd(selected.map(([id, r]) => ({ catalogItemId: id, title: r.title, qty: r.qty, priceToman: r.price })));
        }}>
          {selected.length === 0 ? "افزودن کالا" : `افزودن ${formatNumber(selected.length)} قلم`}
        </button>
      </>
    )}>
      <Field label="جستجو">
        <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="نام کالا" aria-label="جستجوی کالا" maxLength={60} />
      </Field>
      {rows === null ? <Skeleton variant="rows" count={4} label="در حال بارگذاری فهرست قیمت" /> : rows.length === 0 ? (
        <p className="muted">کالایی در فهرست قیمت نیست.</p>
      ) : (
        <div className="pick-list">
          {rows.map((row) => {
            const line = picked[row.id];
            const added = taken.has(row.id);
            const set = (patch: Partial<{ qty: string; price: string }>) => setPicked((prev) => ({ ...prev, [row.id]: { ...prev[row.id], ...patch } }));
            return (
              <div key={row.id} className={`pick-item${line ? " on" : ""}`}>
                <button type="button" className="pick-head" aria-pressed={!!line || added} disabled={added} onClick={() => toggle(row)}>
                  <span className="pick-box" aria-hidden="true">{line || added ? "✓" : ""}</span>
                  <span className="pick-title">{partName(row)}</span>
                  {added ? <span className="muted small">اضافه شده</span>
                    : row.defaultPriceRials > 0 && <span className="muted small font-num">{formatNumber(tomanOf(row.defaultPriceRials))}</span>}
                </button>
                {line && (
                  <div className="pick-fields">
                    <Field label="تعداد"><NumberInput value={line.qty} max={4} onChange={(v) => set({ qty: v })} /></Field>
                    <Field label="فروش هر عدد"><NumberInput value={line.price} max={11} suffix="تومان" onChange={(v) => set({ price: v })} /></Field>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </BottomSheet>
  );
}
