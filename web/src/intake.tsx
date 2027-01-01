import { clearDraft, isBlank, loadDraft, saveDraft } from "./draft";
import { FuelGauge } from "./fuel";
import { SelectField, SelectSheet } from "./sheet";
import { ROLE_NAMES } from "./labels";
import { useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from "react";
import { compress, COMPRESS_WORK, videoRejectReason, VideoLimitHint } from "./photos";
import { useFeedback } from "./feedback";
import { api, ApiError } from "./api";
import { trackFlow } from "./usage";
import { MotoPlateInput, PlateInput, PlateView, emptyMotoPlate, emptyPlate } from "./plate";
import { ServicePicker } from "./services";
import { CustomerSource, DoneSection, NewBadge, SourceChips, StepSection, lookupCustomer, type CustomerFull } from "./intakeParts";
import { useIntakeOptions } from "./workshop";
import { Combobox, Field, MobileInput, NumberInput, formatNumber, toLatinDigits } from "./ui";
import { Badge, Skeleton } from "./design";
import {
  ACCOMPANYING, COLORS, FUELS, GEARBOXES, VEHICLE_CATALOG, VEHICLE_KINDS, problemsFor,
  formatMotoPlate, formatPlate, modelYears, type MotoPlateParts, type PlateParts, type VehicleKind,
} from "./vehicles";

type ParentSuggestion = { id: string; number: number; closedAt: string; request: string } | null;
type Assignable = { id: string; name: string; role: string };
type PlateHit = { asset: { id: string; title: string; identifier: string }; customer: { id: string; fullName: string | null; mobile: string } };
type RequestTypeOpt = { key: string; title: string };
type BindingRow = { requestTypeKey: string; source: string };

const faYear = new Intl.NumberFormat("fa-IR", { useGrouping: false });
const toFaDigits = (v: string) => v.replace(/\d/g, (d) => "۰۱۲۳۴۵۶۷۸۹"[Number(d)]);
const STEPS = [
  { n: 1 as const, label: "مشتری و وسیله" },
  { n: 2 as const, label: "شرح پذیرش" },
  { n: 3 as const, label: "بازبینی" },
];
const WORK_REQUEST_TYPES = new Set(["wrenching", "diagnosis", "repair"]);
type AcceptanceSub = "cards" | "details";

/** Hide the kind picker only when the business has exactly one enabled kind. */
function defaultVehicleKind(kinds: { key: VehicleKind }[]): VehicleKind | null {
  return kinds.length === 1 ? kinds[0].key : null;
}

const ICONS = {
  phone: "M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1 1 .4 1.9.7 2.8a2 2 0 0 1-.5 2.1L8 9.9a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.8.7a2 2 0 0 1 1.7 2z",
  vehicle: "M5 17h14M5 17a2 2 0 1 0 4 0M15 17a2 2 0 1 0 4 0M3 17V11l2-5h14l2 5v6M3 11h18",
  gauge: "M12 14l4-4M3.3 17a9 9 0 1 1 17.4 0",
  body: "M12 9v4M12 17h.01M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z",
  problem: "M12 8v4M12 16h.01M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0z",
  list: "M9 11l3 3L22 4M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11",
  camera: "M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2zM12 17a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
  user: "M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
};

function Section({ icon, title, badge, children, tone }: { icon: keyof typeof ICONS; title: string; badge?: ReactNode; children: ReactNode; tone?: "warn" }) {
  return (
    <section className="intake-section">
      <header>
        <span className={`section-icon${tone ? ` ${tone}` : ""}`} aria-hidden="true">
          <svg viewBox="0 0 24 24" width="18" height="18"><path d={ICONS[icon]} /></svg>
        </span>
        <h3>{title}</h3>
        {badge}
      </header>
      {children}
    </section>
  );
}

type Draft = {
  mobile: string; customerName: string; source?: string; assetId: string; kind: VehicleKind | null; brand: string; model: string;
  calendar: "jalali" | "gregorian"; year: string; yearText: string; plate: PlateParts; motoPlate: MotoPlateParts;
  color: string; vin: string; fuelType: string; gearbox: string; odometer: string; fuel: number | null;
  body: "ok" | "damaged" | null; bodyNotes: string; items: string[]; problems: string[]; notes: string; services: string[];
  assigneeId: string; servicesAssigneeId?: string; step: 1 | 2 | 3; acceptanceSub: AcceptanceSub; requestTypes: string[]; motorType: string | null;
};

export function NewCaseView({ draftScope, canAssign, requireAssignee, vehicleKinds, offeredServiceKeys, carChecklistEnabled, checklistsEnabled = true, onCreated, onCancel, onOpenStaff, seedMobile }: {
  /** Person + branch: the unfinished form is kept under this key while moving around the app. */
  draftScope: string;
  canAssign: boolean; requireAssignee: boolean; vehicleKinds: string[];
  offeredServiceKeys?: string[] | null;
  /** Doc 59 §8: non-motorcycle full intake can snapshot the car checklist template. */
  carChecklistEnabled?: boolean;
  checklistsEnabled?: boolean;
  onCreated: (id: string) => void; onCancel: () => void; onOpenStaff: () => void;
  /** Set when intake is opened from a customer profile. A saved draft still wins. */
  seedMobile?: string | null;
}) {
  // Only the vehicle kinds this business takes in (Settings → نوع کسب‌وکار و وسایل نقلیه).
  const kinds = VEHICLE_KINDS.filter((k) => vehicleKinds.includes(k.key));
  // customer
  const [mobile, setMobile] = useState(seedMobile ?? "");
  const [customer, setCustomer] = useState<CustomerFull | null>(null);
  const [lookedUp, setLookedUp] = useState(false);
  const [customerName, setCustomerName] = useState("");
  const [byPlate, setByPlate] = useState(false);
  const [lookupPlate, setLookupPlate] = useState<PlateParts>(emptyPlate());
  const [lookupMiss, setLookupMiss] = useState(false);
  const [wantAssetId, setWantAssetId] = useState<string | null>(null);
  // vehicle
  const [assetId, setAssetId] = useState<string | "new">("new");
  const [kind, setKind] = useState<VehicleKind | null>(() => defaultVehicleKind(kinds));
  const [brand, setBrand] = useState("");
  const [model, setModel] = useState("");
  const [calendar, setCalendar] = useState<"jalali" | "gregorian">("jalali");
  const [year, setYear] = useState("");
  const [yearText, setYearText] = useState("");
  const [source, setSource] = useState("");
  const [editMobile, setEditMobile] = useState(false);
  const [savingCustomer, setSavingCustomer] = useState(false);
  const [justRegistered, setJustRegistered] = useState(false);
  const [allYears, setAllYears] = useState(false);
  const [plate, setPlate] = useState<PlateParts>(emptyPlate());
  const [motoPlate, setMotoPlate] = useState<MotoPlateParts>(emptyMotoPlate());
  const [plateOwner, setPlateOwner] = useState<PlateHit | null>(null);
  const [color, setColor] = useState("");
  const [vin, setVin] = useState("");
  const [fuelType, setFuelType] = useState("");
  const [gearbox, setGearbox] = useState("");
  // condition
  const [odometer, setOdometer] = useState("");
  const [fuel, setFuel] = useState<number | null>(null);
  const [body, setBody] = useState<"ok" | "damaged" | null>(null);
  const [bodyNotes, setBodyNotes] = useState("");
  const [items, setItems] = useState<string[]>([]);
  // job
  const [problems, setProblems] = useState<string[]>([]);
  const [notes, setNotes] = useState("");
  const [services, setServices] = useState<string[]>([]);
  const [assigneeId, setAssigneeId] = useState("");
  const [servicesAssigneeId, setServicesAssigneeId] = useState("");
  const [pickAssignee, setPickAssignee] = useState(false);
  const [pickServicesAssignee, setPickServicesAssignee] = useState(false);
  const [staff, setStaff] = useState<Assignable[] | null>(null);
  const [parent, setParent] = useState<ParentSuggestion>(null);
  const [linkParent, setLinkParent] = useState(false);
  const [step, setStep] = useState<1 | 2 | 3>(1);
  const intakeDone = useRef(false);
  const intakeStarted = useRef(false);
  const intakeStep = useRef("essentials");
  useEffect(() => {
    const stepName = step === 1 ? "essentials" : step === 2 ? "details" : "review";
    intakeStep.current = stepName;
    if (!intakeStarted.current) {
      intakeStarted.current = true;
      trackFlow("flow_start", "intake", stepName);
    } else {
      trackFlow("flow_step", "intake", stepName);
    }
  }, [step]);
  useEffect(() => () => {
    if (!intakeDone.current) trackFlow("flow_abandon", "intake", intakeStep.current);
  }, []);
  const [acceptanceSub, setAcceptanceSub] = useState<AcceptanceSub>("cards");
  const [requestTypes, setRequestTypes] = useState<string[]>([]);
  const [typeCatalog, setTypeCatalog] = useState<RequestTypeOpt[]>([]);
  const [bindings, setBindings] = useState<BindingRow[]>([]);
  const [motorType, setMotorType] = useState<string | null>(null);
  const [sendCustomerSms, setSendCustomerSms] = useState(true);
  const [errors, setErrors] = useState<Record<string, string>>({});
  /** Assignee red border only after an explicit submit attempt on the review step. */
  const [reviewTried, setReviewTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const { notify } = useFeedback();
  // Photos taken at intake stay on the phone (already compressed) until the case exists, then are uploaded.
  const [shots, setShots] = useState<{ blob: Blob; url: string; video?: boolean }[]>([]);
  const [shotBusy, setShotBusy] = useState(false);
  const shotCamera = useRef<HTMLInputElement>(null);
  const shotGallery = useRef<HTMLInputElement>(null);
  useEffect(() => () => shots.forEach((x) => URL.revokeObjectURL(x.url)), []); // eslint-disable-line react-hooks/exhaustive-deps
  async function addShots(files: FileList | null) {
    if (!files || files.length === 0) return;
    setShotBusy(true);
    try {
      const made: { blob: Blob; url: string; video?: boolean }[] = [];
      for (const f of Array.from(files).slice(0, 6)) {
        if (f.type.startsWith("video/")) {
          const reject = await videoRejectReason(f);
          if (reject) { notify(reject, "error"); continue; }
          made.push({ blob: f, url: URL.createObjectURL(f), video: true });
        } else { const blob = await compress(f, COMPRESS_WORK); made.push({ blob, url: URL.createObjectURL(blob) }); }
      }
      setShots((cur) => cur.concat(made).slice(0, 6));
    } finally {
      setShotBusy(false);
      for (const ref of [shotCamera, shotGallery]) {
        if (ref.current) ref.current.value = "";
      }
    }
  }
  function dropShot(i: number) {
    setShots((cur) => { URL.revokeObjectURL(cur[i].url); return cur.filter((_, k) => k !== i); });
  }

  // ── draft: restore once, then keep saving ──
  const [restored, setRestored] = useState(false);
  const [ready, setReady] = useState(false);
  useEffect(() => {
    const d = loadDraft<Draft>(draftScope);
    if (d) {
      const restoredKind = d.kind && kinds.some((k) => k.key === d.kind) ? d.kind : defaultVehicleKind(kinds);
      setMobile(d.mobile); setCustomerName(d.customerName); setSource(d.source ?? ""); setKind(restoredKind); setBrand(d.brand); setModel(d.model);
      setCalendar(d.calendar); setYear(d.year); setYearText(d.yearText); setPlate(d.plate); setMotoPlate(d.motoPlate);
      setColor(d.color); setVin(d.vin); setFuelType(d.fuelType); setGearbox(d.gearbox); setOdometer(d.odometer); setFuel(d.fuel);
      setBody(d.body); setBodyNotes(d.bodyNotes); setItems(d.items); setProblems(d.problems); setNotes(d.notes); setServices(d.services);
      setAssigneeId(d.assigneeId);
      setServicesAssigneeId(d.servicesAssigneeId ?? "");
      setStep(d.step === 2 || d.step === 3 ? d.step : 1);
      setAcceptanceSub(d.acceptanceSub === "details" ? "details" : "cards");
      setRequestTypes(d.requestTypes ?? []);
      setMotorType(d.motorType ?? null);
      // An existing vehicle is picked again once the customer is looked up.
      if (d.assetId !== "new") setWantAssetId(d.assetId);
      setRestored(true);
    }
    setReady(true);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  useEffect(() => {
    if (!ready) return;
    const data: Draft = { mobile, customerName, source, assetId, kind, brand, model, calendar, year, yearText, plate, motoPlate, color, vin, fuelType, gearbox,
      odometer, fuel, body, bodyNotes, items, problems, notes, services, assigneeId, servicesAssigneeId, step, acceptanceSub, requestTypes, motorType };
    const t = setTimeout(() => {
      const { step: _step, acceptanceSub: _sub, ...rest } = data;
      const blank = isBlank({ ...rest, assetId: "", calendar: "", requestTypes: [], motorType: null });
      if (blank) clearDraft(draftScope); else saveDraft(draftScope, data);
    }, 400);
    return () => clearTimeout(t);
  }, [ready, draftScope, mobile, customerName, source, assetId, kind, brand, model, calendar, year, yearText, plate, motoPlate, color, vin, fuelType, gearbox,
    odometer, fuel, body, bodyNotes, items, problems, notes, services, assigneeId, servicesAssigneeId, step, acceptanceSub, requestTypes, motorType]);

  function discardDraft() {
    clearDraft(draftScope);
    onCancel();
  }

  useEffect(() => {
    if (canAssign) api<Assignable[]>("/api/v1/staff/assignable").then(setStaff).catch(() => setStaff([]));
  }, [canAssign]);
  useEffect(() => {
    api<RequestTypeOpt[]>("/api/v1/cases/request-types").then(setTypeCatalog).catch(() => setTypeCatalog([]));
    api<{ bindings: BindingRow[] }>("/api/v1/request-type-checklist-bindings")
      .then((d) => setBindings(d.bindings ?? [])).catch(() => setBindings([]));
  }, []);

  useEffect(() => {
    setCustomer(null);
    setLookedUp(false);
    setJustRegistered(false);
    setAssetId("new");
    if (mobile.length !== 11) return;
    let alive = true;
    setEditMobile(false);
    lookupCustomer(mobile)
      .then((found) => {
        if (!alive || !found) return;
        setCustomer(found);
        const wanted = found.assets.find((x) => x.id === wantAssetId);
        if (wanted) setAssetId(wanted.id);
        else if (found.assets.length > 0) setAssetId(found.assets[found.assets.length - 1].id);
      })
      .catch(() => {})
      .finally(() => { if (alive) setLookedUp(true); });
    return () => { alive = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mobile]);

  const lookupId = formatPlate(lookupPlate);
  useEffect(() => {
    setLookupMiss(false);
    if (!byPlate || !lookupId) return;
    api<PlateHit>(`/api/v1/assets/lookup?identifier=${encodeURIComponent(lookupId)}`)
      .then((hit) => {
        setWantAssetId(hit.asset.id);
        setMobile(hit.customer.mobile);
        setByPlate(false);
      })
      .catch(() => {
        setLookupMiss(true);
        setPlate(lookupPlate);
      });
  }, [byPlate, lookupId, lookupPlate]);

  useEffect(() => {
    setParent(null);
    if (assetId === "new") return;
    api<ParentSuggestion>(`/api/v1/cases/suggest-parent?assetId=${assetId}`).then(setParent).catch(() => {});
  }, [assetId]);

  const catalog = kind ? VEHICLE_CATALOG[kind] : {};
  // Keep «سایر» and any free-typed brand/model — Enter in Combobox must not wipe them.
  const brands = [...Object.keys(catalog).filter((b) => b !== "سایر"), "سایر"];
  const models = (catalog[brand.trim()] ?? []).map((m) => m[0]);
  const modelEntry = (catalog[brand.trim()] ?? []).find((m) => m[0] === model.trim());
  const years = useMemo(() => modelYears(modelEntry, calendar, allYears), [modelEntry, calendar, allYears]);

  const newVehicle = assetId === "new";
  const assetKindRaw = newVehicle ? null : customer?.assets.find((a) => a.id === assetId)?.kind ?? null;
  const vehicleKind = (newVehicle ? kind : (assetKindRaw as VehicleKind | null) ?? kind) ?? null;
  // Legacy assets may be stored as "vehicle"; a motorcycle-only shop still needs motor-type + moto plate.
  const shopMotoOnly = kinds.length === 1 && kinds[0].key === "motorcycle";
  const isMoto = vehicleKind === "motorcycle"
    || shopMotoOnly
    || ((assetKindRaw === "vehicle" || assetKindRaw == null) && kind === "motorcycle");
  const custom = useIntakeOptions();
  const needsMotorcycleChecklist = !checklistsEnabled || !isMoto ? false : requestTypes.some((k) =>
    bindings.some((b) => b.requestTypeKey === k && b.source === "motorcycle"));
  const needsCarChecklist = checklistsEnabled && !!carChecklistEnabled && !isMoto && !!vehicleKind;
  const wantsProblems = requestTypes.some((k) => WORK_REQUEST_TYPES.has(k));
  const wantsOther = requestTypes.includes("other");
  const wantsServices = wantsProblems;
  const plateId = isMoto ? formatMotoPlate(motoPlate) : formatPlate(plate);
  const plateStarted = isMoto ? !!(motoPlate.top || motoPlate.bottom) : !!(plate.two || plate.letter || plate.three || plate.region);

  useEffect(() => {
    setPlateOwner(null);
    if (assetId !== "new" || !plateId) return;
    api<PlateHit>(`/api/v1/assets/lookup?identifier=${encodeURIComponent(plateId)}`).then(setPlateOwner).catch(() => {});
  }, [assetId, plateId]);

  const toggle = (list: string[], set: (v: string[]) => void, v: string) =>
    set(list.includes(v) ? list.filter((x) => x !== v) : [...list, v]);

  function pickKind(k: VehicleKind) {
    setKind(k);
    setBrand("");
    setModel("");
    setYear("");
    setYearText("");
    setAllYears(false);
    setErrors((e) => ({ ...e, vehicle: "", plate: "" }));
  }

  function validateStep(s: 1 | 2 | 3): Record<string, string> {
    const local: Record<string, string> = {};
    if (s >= 1) {
      if (mobile.length !== 11) local.mobile = "شماره همراه باید ۱۱ رقم باشد.";
      if (newVehicle && !kind) local.vehicle = kinds.length > 1 ? "نوع وسیله را انتخاب کنید." : "در تنظیمات کسب‌وکار یک نوع وسیله را فعال کنید.";
      else if (newVehicle && !(brand.trim() && model.trim())) local.vehicle = "برند و مدل را انتخاب کنید.";
      if (plateStarted && !plateId) local.plate = "پلاک کامل نیست.";
      if (plateOwner && plateOwner.customer.mobile !== mobile) local.plate = "این پلاک برای مشتری دیگری ثبت شده است.";
    }
    if (s >= 2) {
      if (requestTypes.length === 0) local.requestTypes = "حداقل یک نوع درخواست انتخاب کنید.";
      if (s >= 3 || acceptanceSub === "details") {
        if (needsMotorcycleChecklist && !motorType) local.motorType = "نوع موتور (دنده‌ای یا اتومات) را مشخص کنید.";
      }
    }
    if (s >= 3) {
      if (requireAssignee && canAssign && !assigneeId) local.assignee = "مسئول پرونده را انتخاب کنید.";
    }
    return local;
  }

  function goNext() {
    if (step === 2 && acceptanceSub === "cards") {
      const local = validateStep(2);
      delete local.motorType;
      if (Object.keys(local).length) {
        setErrors(local);
        requestAnimationFrame(() => document.querySelector(".intake .error")?.scrollIntoView({ block: "center" }));
        return;
      }
      setErrors({});
      setAcceptanceSub("details");
      return;
    }
    const local = validateStep(step);
    if (Object.keys(local).length) {
      setErrors(local);
      requestAnimationFrame(() => document.querySelector(".intake .error")?.scrollIntoView({ block: "center" }));
      return;
    }
    setErrors({});
    setReviewTried(false);
    if (step === 1) {
      if (!customer && lookedUp) {
        void saveCustomer().then((ok) => { if (ok) { setStep(2); setAcceptanceSub("cards"); } });
        return;
      }
      setStep(2);
      setAcceptanceSub("cards");
      return;
    }
    if (step === 2) {
      setStep(3);
      return;
    }
  }

  function goBack() {
    if (step === 2 && acceptanceSub === "details") {
      setAcceptanceSub("cards");
      setErrors({});
      return;
    }
    setStep((s) => (s > 1 ? ((s - 1) as 1 | 2 | 3) : s));
    if (step === 2) setAcceptanceSub("cards");
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (busy || step !== 3) return;
    setReviewTried(true);
    const local = validateStep(3);
    if (Object.keys(local).length) {
      setErrors(local);
      requestAnimationFrame(() => document.querySelector(".intake .error")?.scrollIntoView({ block: "center" }));
      return;
    }

    const attributes: Record<string, string> = {};
    if (brand.trim()) attributes.brand = brand.trim();
    if (model.trim()) attributes.model = model.trim();
    if (year) { attributes.year = year; attributes.yearCalendar = calendar; }
    if (color) attributes.color = color;
    if (vin.trim()) attributes.vin = vin.trim().toUpperCase();
    if (fuelType) attributes.fuelType = fuelType;
    if (gearbox) attributes.gearbox = gearbox;
    if (isMoto && motorType) attributes.motorType = motorType;
    const intake: Record<string, string> = {};
    for (const i of items) intake[i] = "دارد";

    setBusy(true);
    setErrors({});
    try {
      const created = await api<{ id: string; smsNotice?: string | null }>("/api/v1/cases", {
        body: {
          mobile,
          customerName: customer?.fullName ? undefined : customerName.trim() || undefined,
          assetId: newVehicle ? undefined : assetId,
          newAsset: newVehicle && kind && brand.trim() && model.trim()
            ? { title: `${brand.trim()} ${model.trim()}`, identifier: plateId, kind, attributes }
            : undefined,
          requestTypes,
          reportedProblems: problems,
          motorType: needsCarChecklist ? "car" : (needsMotorcycleChecklist && motorType ? motorType : undefined),
          sendCustomerSms,
          requestedServices: services,
          request: notes.trim(),
          odometerKm: odometer ? Number(odometer) : undefined,
          fuelLevel: fuel ?? undefined,
          bodyStatus: body ?? undefined,
          bodyNotes: body === "damaged" ? bodyNotes.trim() : undefined,
          intake: Object.keys(intake).length ? intake : undefined,
          assigneeId: assigneeId || undefined,
          parentCaseId: parent && linkParent ? parent.id : undefined,
        },
      });
      clearDraft(draftScope);
      let failed = 0;
      for (const shot of shots) {
        try {
          const form = new FormData();
          form.append("file", shot.blob, shot.video ? "video.mp4" : "photo.jpg");
          await api(`/api/v1/cases/${created.id}/attachments`, { body: form });
        } catch { failed++; }
      }
      if (failed > 0) notify(`${formatNumber(failed)} عکس بارگذاری نشد؛ از صفحه‌ی پرونده دوباره اضافه کنید`, "error");
      else if (created.smsNotice) notify(created.smsNotice, "error");
      if (servicesAssigneeId && services.length > 0) {
        try {
          const r = await api<{ assignedCount: number; skippedWageCount: number; unchangedCount: number }>(
            `/api/v1/cases/${created.id}/services/assign-all`,
            { method: "POST", body: { membershipId: servicesAssigneeId } },
          );
          if (r.assignedCount > 0) {
            const name = staff?.find((s) => s.id === servicesAssigneeId)?.name ?? "همکار";
            notify(`همه‌ی خدمات به ${name} سپرده شد`);
          }
        } catch {
          notify("پرونده ثبت شد؛ سپردن یکجای خدمات انجام نشد — از صفحه‌ی پرونده دوباره بسپارید", "error");
        }
      }
      intakeDone.current = true;
      trackFlow("flow_done", "intake", "review");
      onCreated(created.id);
    } catch (err) {
      if (err instanceof ApiError) {
        const f = Object.fromEntries(Object.entries(err.fields).map(([k, v]) => [k === "assigneeId" ? "assignee" : k, v[0]]));
        setErrors(Object.keys(f).length ? f : { form: err.message });
      } else setErrors({ form: "خطا در ارتباط با سرور" });
    } finally {
      setBusy(false);
    }
  }

  /** Saves the new customer now, so the rest of the intake continues for a known customer. */
  async function saveCustomer(): Promise<boolean> {
    if (savingCustomer || mobile.length !== 11) return false;
    setSavingCustomer(true);
    try {
      const created = await api<{ id: string }>("/api/v1/customers", { body: { mobile, fullName: customerName.trim() || undefined, acquisitionSource: source || undefined } });
      setCustomer({ id: created.id, fullName: customerName.trim() || null, acquisitionSource: source || null, assets: [] });
      setJustRegistered(true);
      setErrors((e) => ({ ...e, customer: "" }));
      return true;
    } catch (err) {
      setErrors((e) => ({ ...e, customer: err instanceof ApiError ? err.message : "خطا در ارتباط با سرور" }));
      return false;
    } finally {
      setSavingCustomer(false);
    }
  }

  const sameOwner = plateOwner && plateOwner.customer.mobile === mobile;
  const assigneeSection = canAssign && (
    <Section icon="user" title={requireAssignee ? "مسئول پرونده" : "مسئول پرونده (اختیاری)"}>
      <SelectField label={staff?.find((s) => s.id === assigneeId)?.name}
        invalid={reviewTried && !!errors.assignee}
        placeholder={staff === null ? "در حال بارگذاری…" : requireAssignee ? "انتخاب همکار" : "بعداً تعیین می‌کنم"} onOpen={() => setPickAssignee(true)} />
      <SelectSheet open={pickAssignee} title="مسئول پرونده" value={assigneeId} noneLabel="بعداً تعیین می‌کنم"
        items={(staff ?? []).map((s) => ({ value: s.id, label: s.name, group: ROLE_NAMES[s.role] ?? s.role }))}
        onClose={() => setPickAssignee(false)}
        onSelect={(v) => { setAssigneeId(v ?? ""); setPickAssignee(false); setErrors((e) => ({ ...e, assignee: "" })); }} />
      {reviewTried && errors.assignee && <span className="error">{errors.assignee}</span>}
      {staff && staff.filter((s) => s.role !== "owner").length === 0 && (
        <p className="hint">هنوز همکاری ثبت نکرده‌اید؛ می‌توانید پرونده را به خودتان بسپارید. <button type="button" className="link" onClick={onOpenStaff}>افزودن همکار</button></p>
      )}
    </Section>
  );

  const servicesAssigneeSection = canAssign && services.length > 0 && (
    <Section icon="user" title="همه‌ی خدمات به یک نفر (اختیاری)">
      <p className="hint">بعد از ثبت، همه‌ی خدمات پرونده به همین همکار سپرده می‌شود. بعداً می‌توانید تک‌تک عوض کنید.</p>
      <SelectField label={staff?.find((s) => s.id === servicesAssigneeId)?.name}
        placeholder={staff === null ? "در حال بارگذاری…" : "انتخاب همکار"} onOpen={() => setPickServicesAssignee(true)} />
      <SelectSheet open={pickServicesAssignee} title="همه‌ی خدمات به…" value={servicesAssigneeId || null} noneLabel="بعداً روی پرونده"
        items={(staff ?? []).map((s) => ({ value: s.id, label: s.name, group: ROLE_NAMES[s.role] ?? s.role }))}
        onClose={() => setPickServicesAssignee(false)}
        onSelect={(v) => { setServicesAssigneeId(v ?? ""); setPickServicesAssignee(false); }} />
    </Section>
  );

  const typeTitle = (key: string) => typeCatalog.find((t) => t.key === key)?.title ?? key;

  return (
    <form className="intake" data-step={step} onSubmit={submit} noValidate>
      <div className="intake-title">
        <h2>پذیرش جدید</h2>
        <button type="button" className="icon-button" onClick={onCancel} aria-label="بستن (پیش‌نویس می‌ماند)">✕</button>
      </div>
      <nav className="intake-steps" aria-label="مراحل پذیرش">
        {STEPS.map((s, i) => (
          <button
            key={s.n}
            type="button"
            className={`intake-step${step === s.n ? " on" : ""}${step > s.n ? " done" : ""}`}
            aria-current={step === s.n ? "step" : undefined}
            disabled={s.n > step}
            onClick={() => {
              if (s.n < step) {
                setStep(s.n);
                if (s.n === 2) setAcceptanceSub(step > 2 || requestTypes.length > 0 ? "details" : "cards");
              }
            }}
          >
            <span className="intake-step-n font-num" aria-hidden="true">
              {step > s.n ? "✓" : faYear.format(s.n)}
            </span>
            <span className="intake-step-label">{s.label}</span>
            {i < STEPS.length - 1 && <span className="intake-step-line" aria-hidden="true" />}
          </button>
        ))}
      </nav>
      {restored && (
        <div className="draft-restored" role="status">
          <span className="muted small">ادامه‌ی پیش‌نویس قبلی</span>
          <button type="button" className="link danger" onClick={discardDraft}>حذف و شروع دوباره</button>
        </div>
      )}

      {step === 1 && (<>
      {lookedUp && mobile.length === 11 && !editMobile && !byPlate ? (
        <DoneSection label="۱.۱ · شماره همراه" value={<span dir="ltr" className="font-num">{toFaDigits(mobile)}</span>} onEdit={() => setEditMobile(true)} />
      ) : (
        <StepSection no="۱.۱" title={byPlate ? "جستجو با پلاک" : "شماره همراه مشتری"} tone="current">
          {byPlate ? (
            <>
              <PlateInput value={lookupPlate} onChange={setLookupPlate} />
              {lookupMiss && <p className="hint">این پلاک قبلاً ثبت نشده؛ شماره همراه مشتری را وارد کنید.</p>}
              <button type="button" className="link" onClick={() => setByPlate(false)}>جستجو با شماره همراه</button>
            </>
          ) : (
            <>
              <Field label="موبایل" error={errors.mobile}>
                <MobileInput value={mobile} onChange={(v) => { setWantAssetId(null); setMobile(v); }} autoFocus />
              </Field>
              {mobile.length === 11 && !lookedUp && <Skeleton variant="lines" count={2} label="در حال جستجوی مشتری" />}
              {!mobile && <button type="button" className="link" onClick={() => setByPlate(true)}>یا جستجو با پلاک خودرو</button>}
            </>
          )}
        </StepSection>
      )}

      {customer && (
        <StepSection no="۱.۲" title={customer.fullName ?? "بدون نام"} badge={<Badge tone="good">{justRegistered ? "مشتری ثبت شد" : "مشتری قبلی"}</Badge>}>
          {customer.assets.length > 0 && <p className="muted small">{formatNumber(customer.assets.length)} وسیله ثبت‌شده</p>}
          <CustomerSource customerId={customer.id} value={customer.acquisitionSource}
            onSaved={(v) => setCustomer((c) => c && { ...c, acquisitionSource: v })} />
        </StepSection>
      )}
      {!customer && lookedUp && (
        <StepSection no="۱.۲" title="معرفی مشتری" badge={<NewBadge />} tone="current">
          <Field label="نام و نام خانوادگی" error={errors.customerName}>
            <input value={customerName} onChange={(e) => setCustomerName(e.target.value)} maxLength={120} />
          </Field>
          <div className="field">
            <span className="label">چطور با ما آشنا شدید؟</span>
            <SourceChips value={source} onChange={setSource} />
          </div>
          {errors.customer && <span className="error">{errors.customer}</span>}
          <button type="button" className="primary block" onClick={() => void saveCustomer()} disabled={savingCustomer} aria-busy={savingCustomer}>
            {savingCustomer ? "در حال ثبت مشتری…" : "ثبت مشتری و ادامه"}
          </button>
        </StepSection>
      )}

      {!customer && <StepSection no="۱.۳" title="وسیله نقلیه" tone="pending" />}
      {customer && (
      <StepSection no="۱.۳" title="وسیله نقلیه">
        {customer && customer.assets.length > 0 && (
          <div className="chips">
            {customer.assets.map((a) => (
              <button type="button" key={a.id} className={`chip-button${assetId === a.id ? " active" : ""}`}
                onClick={() => {
                  setAssetId(a.id);
                  if (a.kind && kinds.some((k) => k.key === a.kind)) setKind(a.kind as VehicleKind);
                }}>
                {a.title}{a.identifier ? <> · <PlateView identifier={a.identifier} /></> : ""}
              </button>
            ))}
            <button type="button" className={`chip-button${newVehicle ? " active" : ""}`}
              onClick={() => { setAssetId("new"); setKind(defaultVehicleKind(kinds)); }}>+ وسیله دیگر</button>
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
                {!kind && errors.vehicle && <span className="error">{errors.vehicle}</span>}
              </div>
            )}
            {kind && (
              <div className="grid-2">
                <Field label="برند" error={errors.vehicle}>
                  <Combobox label="برند" value={brand} options={brands} placeholder="جستجوی برند یا تایپ آزاد"
                    onChange={(v) => { setBrand(v); setModel(""); setYear(""); setYearText(""); setAllYears(false); setErrors((e) => ({ ...e, vehicle: "" })); }} />
                </Field>
                <Field label="مدل">
                  <Combobox label="مدل" value={model} options={models} placeholder={brand.trim() ? "جستجوی مدل یا تایپ آزاد" : "اول برند"}
                    disabled={!brand.trim()} onChange={(v) => { setModel(v); setYear(""); setYearText(""); setAllYears(false); }} />
                </Field>
                <p className="hint">اگر برند یا مدل در فهرست نبود، همان متن را بنویسید؛ با ثبت پذیرش ذخیره می‌شود.</p>
              </div>
            )}
            {kinds.length === 0 && <p className="hint">در تنظیمات کسب‌وکار حداقل یک نوع وسیله را فعال کنید.</p>}

            {kind && model.trim() && (
              <div className="field">
                <div className="label-row">
                  <span className="label">سال ساخت</span>
                  <span className="segmented" role="radiogroup" aria-label="تقویم سال ساخت">
                    <button type="button" role="radio" aria-checked={calendar === "jalali"} className={calendar === "jalali" ? "on" : ""} onClick={() => { setCalendar("jalali"); setYear(""); }}>شمسی</button>
                    <button type="button" role="radio" aria-checked={calendar === "gregorian"} className={calendar === "gregorian" ? "on" : ""} onClick={() => { setCalendar("gregorian"); setYear(""); }}>میلادی</button>
                  </span>
                </div>
                <Combobox label="سال ساخت" value={yearText} placeholder="جستجوی سال، مثلاً ۱۳۹۸"
                  options={years.map((y) => faYear.format(y))}
                  onChange={(v) => {
                    setYearText(v);
                    const digits = toLatinDigits(v).replace(/\D/g, "");
                    setYear(digits.length === 4 ? digits : "");
                    if (digits.length === 4 && !years.includes(Number(digits))) setAllYears(true);
                  }} />
                {!allYears && modelEntry?.[1] && (
                  <button type="button" className="link small" onClick={() => setAllYears(true)}>سال‌های دیگر</button>
                )}
              </div>
            )}

            {kind && (
              <div className="field">
                <span className="label">پلاک <span className="muted small">(اختیاری)</span></span>
                {isMoto
                  ? <MotoPlateInput value={motoPlate} onChange={setMotoPlate} invalid={!!errors.plate} />
                  : <PlateInput value={plate} onChange={setPlate} invalid={!!errors.plate} />}
                {errors.plate && <span className="error">{errors.plate}</span>}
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

            {model.trim() && (
              <details className="extra">
                <summary>مشخصات تکمیلی وسیله</summary>
                <div className="grid-2">
                  <Field label="رنگ">
                    <select value={color} onChange={(e) => setColor(e.target.value)}>
                      <option value="">—</option>
                      {COLORS.map((c) => <option key={c}>{c}</option>)}
                    </select>
                  </Field>
                  <Field label="نوع سوخت">
                    <select value={fuelType} onChange={(e) => setFuelType(e.target.value)}>
                      <option value="">—</option>
                      {FUELS.map((f) => <option key={f}>{f}</option>)}
                    </select>
                  </Field>
                  {!isMoto && (
                    <Field label="گیربکس">
                      <select value={gearbox} onChange={(e) => setGearbox(e.target.value)}>
                        <option value="">—</option>
                        {GEARBOXES.map((g) => <option key={g}>{g}</option>)}
                      </select>
                    </Field>
                  )}
                </div>
                <Field label="شماره شاسی (VIN)">
                  <input dir="ltr" className="font-num vin" value={vin} maxLength={17} autoCapitalize="characters"
                    onChange={(e) => setVin(e.target.value.replace(/[^A-Za-z0-9]/g, "").slice(0, 17))} />
                </Field>
              </details>
            )}
          </>
        )}

        {parent && (
          <label className="check">
            <input type="checkbox" checked={linkParent} onChange={(e) => setLinkParent(e.target.checked)} />
            <span>برگشتی پرونده <span className="font-num">#{faYear.format(parent.number)}</span></span>
          </label>
        )}
      </StepSection>
      )}
      </>)}

      {step === 2 && (<>
      <p className="intake-substep" role="status">
        {acceptanceSub === "cards"
          ? "زیرمرحله ۱ از ۲ — نوع درخواست را انتخاب کنید"
          : "زیرمرحله ۲ از ۲ — جزئیات پذیرش"}
      </p>

      {acceptanceSub === "cards" && (
        <StepSection no="۲.۱" title="نوع درخواست" badge={requestTypes.length > 0 && <span className="badge good">{formatNumber(requestTypes.length)} نوع</span>}>
          <p className="hint">می‌توانید چند نوع را با هم انتخاب کنید. با «ادامه» وارد جزئیات می‌شوید؛ انتخاب کارت خودکار جابه‌جا نمی‌کند.</p>
          <div className="request-type-cards" role="group" aria-label="نوع درخواست">
            {typeCatalog.map((t) => (
              <button type="button" key={t.key} aria-pressed={requestTypes.includes(t.key)}
                className={`request-type-card${requestTypes.includes(t.key) ? " on" : ""}`}
                onClick={() => { toggle(requestTypes, setRequestTypes, t.key); setErrors((e) => ({ ...e, requestTypes: "" })); }}>
                {t.title}
              </button>
            ))}
          </div>
          {errors.requestTypes && <span className="error">{errors.requestTypes}</span>}
        </StepSection>
      )}

      {acceptanceSub === "details" && (<>
      {needsMotorcycleChecklist && (
        <Section icon="gauge" title="نوع موتور">
          <div className="actions" role="radiogroup" aria-label="نوع موتور">
            <button type="button" role="radio" aria-checked={motorType === "geared"}
              className={`toggle${motorType === "geared" ? " on" : ""}`}
              onClick={() => { setMotorType("geared"); setErrors((e) => ({ ...e, motorType: "" })); }}>دنده‌ای</button>
            <button type="button" role="radio" aria-checked={motorType === "automatic"}
              className={`toggle${motorType === "automatic" ? " on" : ""}`}
              onClick={() => { setMotorType("automatic"); setErrors((e) => ({ ...e, motorType: "" })); }}>اتومات</button>
          </div>
          {errors.motorType && <span className="error">{errors.motorType}</span>}
        </Section>
      )}
      {needsCarChecklist && (
        <Section icon="gauge" title="چک‌لیست خودرو">
          <p className="hint">ردیف‌های بازدید خودرو بعد از ثبت پذیرش روی پرونده قابل تیک‌زدن هستند. هیچ‌کدام اجباری نیست.</p>
        </Section>
      )}

      {wantsProblems && (
        <Section icon="problem" title="ایراد اعلامی مشتری">
          <p className="hint">برای سرویس و بازدید، عیب‌یابی و تعمیر؛ تشخیص فنی بعداً روی پرونده ثبت می‌شود.</p>
          <div className="chips">
            {(custom.problems ?? problemsFor(vehicleKind)).map((p) => (
              <button type="button" key={p} aria-pressed={problems.includes(p)} className={`chip-button${problems.includes(p) ? " active" : ""}`}
                onClick={() => toggle(problems, setProblems, p)}>{p}</button>
            ))}
          </div>
          <textarea rows={2} value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={2000}
            placeholder="شرح مشتری به زبان خودش (اختیاری)" aria-label="شرح ایراد" />
        </Section>
      )}

      {wantsOther && !wantsProblems && (
        <Section icon="list" title="شرح درخواست (سایر)">
          <textarea rows={3} value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={2000}
            placeholder="مثلاً تعویض چرخ یا درخواستی که در فهرست نیست (اختیاری)" aria-label="شرح درخواست سایر" />
        </Section>
      )}

      {wantsServices && (
        <Section icon="list" title="خدمات درخواستی" badge={services.length > 0 && <span className="badge good">{formatNumber(services.length)} خدمت</span>}>
          <ServicePicker value={services} onChange={setServices} kind={vehicleKind} custom={custom.serviceCategories} offeredServiceKeys={offeredServiceKeys} />
        </Section>
      )}

      <Section icon="camera" title="عکس و فیلم وسیله (اختیاری)" badge={shots.length > 0 && <span className="badge good">{formatNumber(shots.length)} مورد</span>}>
        <input ref={shotCamera} type="file" accept="image/*,video/*" capture="environment" multiple hidden onChange={(e) => { void addShots(e.target.files); }} />
        <input ref={shotGallery} type="file" accept="image/*,video/*" multiple hidden onChange={(e) => { void addShots(e.target.files); }} />
        {shots.length > 0 && (
          <div className="photo-grid">
            {shots.map((x, i) => (
              <div className="photo-thumb" key={x.url}>
                {x.video ? <video src={x.url} muted playsInline preload="metadata" /> : <img src={x.url} alt={`عکس ${formatNumber(i + 1)}`} />}
                <button type="button" className="photo-remove" aria-label="حذف این عکس" onClick={() => dropShot(i)}>×</button>
              </div>
            ))}
          </div>
        )}
        {shots.length < 6 && (
          <div className="grid-2">
            <button type="button" className="block secondary" onClick={() => shotCamera.current?.click()} disabled={shotBusy || busy} aria-busy={shotBusy}>
              {shotBusy ? "در حال آماده‌سازی…" : "گرفتن عکس / فیلم"}
            </button>
            <button type="button" className="block secondary" onClick={() => shotGallery.current?.click()} disabled={shotBusy || busy} aria-busy={shotBusy}>
              {shotBusy ? "در حال آماده‌سازی…" : "انتخاب از گالری"}
            </button>
          </div>
        )}
        {shots.length < 6 && <VideoLimitHint />}
        <p className="hint">وضعیت ظاهری هنگام تحویل؛ بعد از ثبت در پرونده می‌ماند. فیلم فقط برای کارگاه است.</p>
      </Section>
      </>)}
      </>)}

      {step === 3 && (<>
      <Section icon="list" title="خلاصه پذیرش">
        <ul className="intake-summary">
          <li><span className="muted">مشتری</span> {customer?.fullName || customerName || mobile}</li>
          <li><span className="muted">وسیله</span> {newVehicle ? (brand && model ? `${brand} ${model}` : "—") : (customer?.assets.find((a) => a.id === assetId)?.title ?? "—")}</li>
          <li><span className="muted">نوع درخواست</span> {requestTypes.map(typeTitle).join("، ") || "—"}</li>
          {problems.length > 0 && (
            <li><span className="muted">ایراد اعلامی</span> {problems.join("، ")}</li>
          )}
          {services.length > 0 && (
            <li><span className="muted">خدمات</span> {services.join("، ")}</li>
          )}
          {notes.trim() && (
            <li><span className="muted">{wantsOther && !wantsProblems ? "شرح" : "توضیح مشتری"}</span> {notes.trim()}</li>
          )}
          {shots.length > 0 && (
            <li><span className="muted">رسانه</span> {formatNumber(shots.length)} عکس/فیلم آمادهٔ بارگذاری</li>
          )}
        </ul>
        <p className="hint">چک‌لیست و اقلام مصرفی را بعد از ثبت، روی صفحهٔ پرونده کامل کنید.</p>
      </Section>

      {assigneeSection}
      {servicesAssigneeSection}

      <label className="check intake-sms">
        <input type="checkbox" checked={sendCustomerSms} onChange={(e) => setSendCustomerSms(e.target.checked)} />
        <span>
          <b>ارسال پیامک پذیرش به مشتری</b>
          <small className="muted"> لینک پیگیری پرونده هم فرستاده می‌شود (اگر پیامک کسب‌وکار فعال باشد).</small>
        </span>
      </label>

      <Section icon="gauge" title="وضعیت هنگام پذیرش (اختیاری)" badge={fuel === null && <span className="badge warn">سوخت مشخص نشده</span>}>
        <Field label="کیلومتر کارکرد" error={errors.odometerKm}>
          <NumberInput value={odometer} onChange={setOdometer} max={7} suffix="کیلومتر" />
        </Field>
        <div className="field">
          <span className="label">میزان سوخت</span>
          <FuelGauge value={fuel} onChange={setFuel} />
        </div>
      </Section>

      <Section icon="body" title="وضعیت بدنه" tone="warn" badge={body === null && <span className="badge warn">بررسی نشده</span>}>
        <div className="actions">
          <button type="button" className={`toggle good${body === "ok" ? " on" : ""}`} onClick={() => setBody("ok")}>بدنه سالم است</button>
          <button type="button" className={`toggle bad${body === "damaged" ? " on" : ""}`} onClick={() => setBody("damaged")}>ثبت آسیب</button>
        </div>
        {body === "damaged" && (
          <Field label="شرح آسیب (محل، نوع)" error={errors.bodyNotes}>
            <textarea rows={2} value={bodyNotes} onChange={(e) => setBodyNotes(e.target.value)} maxLength={500} placeholder="مثلاً خط روی درب جلو راست" />
          </Field>
        )}
        <div className="field">
          <span className="label">همراه وسیله</span>
          <div className="chips">
            {ACCOMPANYING.map((i) => (
              <button type="button" key={i} aria-pressed={items.includes(i)} className={`chip-button${items.includes(i) ? " active" : ""}`}
                onClick={() => toggle(items, setItems, i)}>{i}</button>
            ))}
          </div>
        </div>
      </Section>

      </>)}

      {errors.form && <p className="error" role="alert">{errors.form}</p>}
      <div className="intake-footer">
        {step > 1 && (
          <button type="button" className="block secondary" disabled={busy} onClick={goBack}>
            مرحله قبل
          </button>
        )}
        {step < 3 ? (
          <button key="intake-next" type="button" className="primary block big" onClick={goNext}>
            {step === 2 && acceptanceSub === "cards" ? "ادامه به جزئیات" : "ادامه"}
          </button>
        ) : (
          <button key="intake-submit" type="submit" className="primary block big" disabled={busy} aria-busy={busy}>
            {busy ? (shots.length > 0 ? "در حال ثبت پذیرش و عکس‌ها…" : "در حال ثبت پذیرش…") : "ثبت و ساخت پرونده"}
          </button>
        )}
      </div>
    </form>
  );
}
