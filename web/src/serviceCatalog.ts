/** Platform service catalog (mirrors Arte.Core ServiceCatalog — stable keys; titles are display-only). */

export type CatalogDomain = { key: string; titleFa: string; experimental: boolean };
export type CatalogService = {
  key: string;
  domainKey: string;
  titleFa: string;
  vehicleKinds: string[];
  experimental: boolean;
  /** Category names from vehicles.ts unlocked for intake; empty = profile-only. */
  intakeCategories: string[];
};

export const CATALOG_DOMAINS: CatalogDomain[] = [
  { key: "car_repair", titleFa: "تعمیر و سرویس خودرو", experimental: false },
  { key: "car_body", titleFa: "بدنه، صافکاری و رنگ خودرو", experimental: false },
  { key: "oil_service", titleFa: "تعویض روغن و سرویس دوره‌ای", experimental: false },
  { key: "car_electrical", titleFa: "برق و باتری خودرو", experimental: false },
  { key: "diagnostics", titleFa: "دیاگ و عیب‌یابی", experimental: false },
  { key: "tires", titleFa: "تایر، چرخ و جلوبندی", experimental: false },
  { key: "ac", titleFa: "کولر و تهویهٔ خودرو", experimental: false },
  { key: "motorcycle", titleFa: "تعمیر و سرویس موتورسیکلت", experimental: false },
  { key: "glass_accessories", titleFa: "شیشه و تجهیزات خودرو", experimental: true },
  { key: "detailing", titleFa: "دیتیلینگ و شست‌وشو", experimental: true },
  { key: "roadside", titleFa: "امدادی/سیار و حمل وسیله", experimental: true },
  { key: "appliance_building", titleFa: "تعمیر لوازم خانگی و خدمات ساختمانی", experimental: true },
];

const CAR = ["car", "suv", "van", "pickup"];
const MOTO = ["motorcycle"];
const BOTH = [...CAR, ...MOTO];

export const CATALOG_SERVICES: CatalogService[] = [
  { key: "car.engine", domainKey: "car_repair", titleFa: "موتور", vehicleKinds: CAR, experimental: false, intakeCategories: ["فنی و مکانیکی"] },
  { key: "car.gearbox", domainKey: "car_repair", titleFa: "گیربکس و کلاچ", vehicleKinds: CAR, experimental: false, intakeCategories: ["گیربکس و کلاچ"] },
  { key: "car.brakes", domainKey: "car_repair", titleFa: "ترمز", vehicleKinds: CAR, experimental: false, intakeCategories: ["ترمز"] },
  { key: "car.suspension", domainKey: "car_repair", titleFa: "جلوبندی و تعلیق", vehicleKinds: CAR, experimental: false, intakeCategories: ["جلوبندی و تعلیق"] },
  { key: "car.technical_service", domainKey: "car_repair", titleFa: "سرویس فنی", vehicleKinds: CAR, experimental: false, intakeCategories: ["فنی و مکانیکی"] },
  { key: "car.parts_replace", domainKey: "car_repair", titleFa: "تعویض قطعه", vehicleKinds: CAR, experimental: false, intakeCategories: ["فنی و مکانیکی"] },
  { key: "car.body_work", domainKey: "car_body", titleFa: "صافکاری", vehicleKinds: CAR, experimental: false, intakeCategories: ["بدنه"] },
  { key: "car.body_panel", domainKey: "car_body", titleFa: "تعویض قطعهٔ بدنه", vehicleKinds: CAR, experimental: false, intakeCategories: ["بدنه"] },
  { key: "car.body_prep", domainKey: "car_body", titleFa: "آماده‌سازی", vehicleKinds: CAR, experimental: false, intakeCategories: ["بدنه"] },
  { key: "car.paint", domainKey: "car_body", titleFa: "نقاشی/رنگ", vehicleKinds: CAR, experimental: false, intakeCategories: ["بدنه"] },
  { key: "car.polish", domainKey: "car_body", titleFa: "پولیش و پرداخت", vehicleKinds: CAR, experimental: false, intakeCategories: ["بدنه"] },
  { key: "oil.engine", domainKey: "oil_service", titleFa: "روغن موتور", vehicleKinds: BOTH, experimental: false, intakeCategories: ["سرویس دوره‌ای"] },
  { key: "oil.gearbox", domainKey: "oil_service", titleFa: "روغن گیربکس", vehicleKinds: CAR, experimental: false, intakeCategories: ["گیربکس و کلاچ", "سرویس دوره‌ای"] },
  { key: "oil.filters", domainKey: "oil_service", titleFa: "فیلترها", vehicleKinds: BOTH, experimental: false, intakeCategories: ["سرویس دوره‌ای"] },
  { key: "oil.periodic", domainKey: "oil_service", titleFa: "بازدید و سرویس دوره‌ای", vehicleKinds: BOTH, experimental: false, intakeCategories: ["سرویس دوره‌ای"] },
  { key: "elec.battery", domainKey: "car_electrical", titleFa: "تست/تعویض باتری", vehicleKinds: CAR, experimental: false, intakeCategories: ["برق و الکترونیک"] },
  { key: "elec.alternator", domainKey: "car_electrical", titleFa: "دینام", vehicleKinds: CAR, experimental: false, intakeCategories: ["برق و الکترونیک"] },
  { key: "elec.starter", domainKey: "car_electrical", titleFa: "استارت", vehicleKinds: CAR, experimental: false, intakeCategories: ["برق و الکترونیک"] },
  { key: "elec.wiring", domainKey: "car_electrical", titleFa: "سیم‌کشی و روشنایی", vehicleKinds: CAR, experimental: false, intakeCategories: ["برق و الکترونیک"] },
  { key: "diag.scan", domainKey: "diagnostics", titleFa: "تست تشخیصی و دیاگ", vehicleKinds: BOTH, experimental: false, intakeCategories: ["برق و الکترونیک", "فنی و مکانیکی", "برق"] },
  { key: "tire.replace", domainKey: "tires", titleFa: "تعویض لاستیک", vehicleKinds: BOTH, experimental: false, intakeCategories: ["لاستیک و رینگ"] },
  { key: "tire.puncture", domainKey: "tires", titleFa: "پنچرگیری", vehicleKinds: BOTH, experimental: false, intakeCategories: ["لاستیک و رینگ"] },
  { key: "tire.balance", domainKey: "tires", titleFa: "بالانس", vehicleKinds: CAR, experimental: false, intakeCategories: ["جلوبندی و تعلیق", "لاستیک و رینگ"] },
  { key: "tire.alignment", domainKey: "tires", titleFa: "میزان فرمان", vehicleKinds: CAR, experimental: false, intakeCategories: ["جلوبندی و تعلیق"] },
  { key: "tire.rim", domainKey: "tires", titleFa: "رینگ", vehicleKinds: BOTH, experimental: false, intakeCategories: ["لاستیک و رینگ"] },
  { key: "ac.diagnose", domainKey: "ac", titleFa: "عیب‌یابی کولر/بخاری", vehicleKinds: CAR, experimental: false, intakeCategories: ["کولر و بخاری"] },
  { key: "ac.service", domainKey: "ac", titleFa: "سرویس کولر/بخاری", vehicleKinds: CAR, experimental: false, intakeCategories: ["کولر و بخاری"] },
  { key: "ac.charge", domainKey: "ac", titleFa: "شارژ و تعمیر کولر", vehicleKinds: CAR, experimental: false, intakeCategories: ["کولر و بخاری"] },
  { key: "moto.periodic", domainKey: "motorcycle", titleFa: "سرویس دوره‌ای موتور", vehicleKinds: MOTO, experimental: false, intakeCategories: ["سرویس دوره‌ای"] },
  { key: "moto.engine", domainKey: "motorcycle", titleFa: "موتور موتورسیکلت", vehicleKinds: MOTO, experimental: false, intakeCategories: ["فنی و مکانیکی"] },
  { key: "moto.drivetrain", domainKey: "motorcycle", titleFa: "زنجیر/CVT/انتقال قدرت", vehicleKinds: MOTO, experimental: false, intakeCategories: ["انتقال قدرت"] },
  { key: "moto.brakes", domainKey: "motorcycle", titleFa: "ترمز موتور", vehicleKinds: MOTO, experimental: false, intakeCategories: ["ترمز"] },
  { key: "moto.electrical", domainKey: "motorcycle", titleFa: "برق موتور", vehicleKinds: MOTO, experimental: false, intakeCategories: ["برق"] },
  { key: "moto.tires", domainKey: "motorcycle", titleFa: "لاستیک موتور", vehicleKinds: MOTO, experimental: false, intakeCategories: ["لاستیک و رینگ"] },
  { key: "moto.body", domainKey: "motorcycle", titleFa: "بدنه و قاب", vehicleKinds: MOTO, experimental: false, intakeCategories: ["بدنه و قاب"] },
  { key: "glass.replace", domainKey: "glass_accessories", titleFa: "تعویض شیشه", vehicleKinds: CAR, experimental: true, intakeCategories: [] },
  { key: "glass.tint", domainKey: "glass_accessories", titleFa: "دودی", vehicleKinds: CAR, experimental: true, intakeCategories: [] },
  { key: "glass.audio", domainKey: "glass_accessories", titleFa: "صوتی و نصب تجهیزات", vehicleKinds: CAR, experimental: true, intakeCategories: [] },
  { key: "detail.wash", domainKey: "detailing", titleFa: "دیتیلینگ و شست‌وشو", vehicleKinds: BOTH, experimental: true, intakeCategories: [] },
  { key: "detail.polish", domainKey: "detailing", titleFa: "پولیش تخصصی", vehicleKinds: BOTH, experimental: true, intakeCategories: [] },
  { key: "road.assist", domainKey: "roadside", titleFa: "امداد و خدمات سیار", vehicleKinds: [], experimental: true, intakeCategories: [] },
  { key: "road.tow", domainKey: "roadside", titleFa: "حمل وسیله", vehicleKinds: [], experimental: true, intakeCategories: [] },
  { key: "appl.repair", domainKey: "appliance_building", titleFa: "تعمیر لوازم خانگی", vehicleKinds: [], experimental: true, intakeCategories: [] },
  { key: "build.visit", domainKey: "appliance_building", titleFa: "بازدید میدانی ساختمانی", vehicleKinds: [], experimental: true, intakeCategories: [] },
];

const byKey = Object.fromEntries(CATALOG_SERVICES.map((s) => [s.key, s]));
const domainByKey = Object.fromEntries(CATALOG_DOMAINS.map((d) => [d.key, d]));

/** Doc 62 §4 — mirrors Arte.Core BusinessTypes. */
export const BUSINESS_TYPE_OPTIONS: { key: string; label: string; hint: string }[] = [
  { key: "motorcycle_repair", label: "موتورسازی", hint: "تعمیر و سرویس موتورسیکلت" },
  { key: "car_repair", label: "تعمیرگاه خودرو", hint: "مکانیکی، بدنه، برق و دیاگ" },
  { key: "quick_service", label: "تعویض روغن و آپاراتی", hint: "روغن، تایر و باتری" },
  { key: "multi", label: "چندکاره", hint: "خودرو و موتور با هم" },
  { key: "other", label: "سایر", hint: "اگر در چهار گزینه نبود" },
];

export function businessTypeLabel(key: string | null | undefined): string {
  return BUSINESS_TYPE_OPTIONS.find((t) => t.key === key)?.label ?? key ?? "—";
}

/** Non-experimental domain keys allowed for a business type (doc 62 §4.3). */
export function domainKeysForBusinessType(type: string): string[] {
  switch (type) {
    case "motorcycle_repair": return ["motorcycle", "oil_service", "tires"];
    case "car_repair": return ["car_repair", "car_body", "car_electrical", "diagnostics", "tires", "ac", "oil_service"];
    case "quick_service": return ["oil_service", "tires", "car_electrical"];
    case "multi":
    case "other": return CATALOG_DOMAINS.filter((d) => !d.experimental).map((d) => d.key);
    default: return [];
  }
}

/** All non-experimental service keys in the domains of this type (signup defaults: all on). */
export function defaultServiceKeysForBusinessType(type: string): string[] {
  const allowed = new Set(domainKeysForBusinessType(type));
  return CATALOG_SERVICES.filter((s) => !s.experimental && allowed.has(s.domainKey)).map((s) => s.key);
}

export function domainsForBusinessType(type: string | null | undefined, hideExperimental = true): CatalogDomain[] {
  if (!type) {
    return hideExperimental ? CATALOG_DOMAINS.filter((d) => !d.experimental) : [...CATALOG_DOMAINS];
  }
  const allowed = new Set(domainKeysForBusinessType(type));
  return CATALOG_DOMAINS.filter((d) => allowed.has(d.key) && (!hideExperimental || !d.experimental));
}

export function servicesForBusinessType(type: string | null | undefined, hideExperimental = true): CatalogService[] {
  const domains = new Set(domainsForBusinessType(type, hideExperimental).map((d) => d.key));
  return CATALOG_SERVICES.filter((s) => domains.has(s.domainKey) && (!hideExperimental || !s.experimental));
}

export function profileSummary(keys: string[]): string {
  const list = [...new Set(keys.filter((k) => byKey[k]))];
  if (list.length === 0) return "هنوز خدماتی برای این مجموعه مشخص نشده است.";
  const domainTitles = [...new Set(list.map((k) => domainByKey[byKey[k].domainKey].titleFa))];
  const serviceTitles = list.map((k) => byKey[k].titleFa);
  const shown = serviceTitles.length <= 4 ? serviceTitles : [...serviceTitles.slice(0, 3), `و ${serviceTitles.length - 3} مورد دیگر`];
  const domainPart = domainTitles.length <= 3
    ? domainTitles.join("، ")
    : `${domainTitles.slice(0, 2).join("، ")} و ${domainTitles.length - 2} حوزهٔ دیگر`;
  return `مجموعهٔ شما در حوزهٔ ${domainPart} خدمات ${shown.join("، ")} را ارائه می‌دهد.`;
}

/** Null offeredKeys → legacy (no filter). Empty set → configured but nothing for this vehicle. */
export function intakeCategoriesFor(offeredKeys: string[] | null | undefined, kind: string | null | undefined): Set<string> | null {
  if (offeredKeys == null) return null;
  const cats = new Set<string>();
  for (const key of offeredKeys) {
    const s = byKey[key];
    if (!s || s.experimental || s.intakeCategories.length === 0) continue;
    if (kind && s.vehicleKinds.length > 0 && !s.vehicleKinds.includes(kind)) continue;
    for (const c of s.intakeCategories) cats.add(c);
  }
  return cats;
}

export function filterServiceCategories(
  categories: { name: string; services: string[] }[],
  offeredKeys: string[] | null | undefined,
  kind: string | null | undefined,
): { name: string; services: string[] }[] {
  const allowed = intakeCategoriesFor(offeredKeys, kind);
  if (allowed == null) return categories;
  return categories.filter((c) => allowed.has(c.name));
}

/** Quick intake (doc 59): every oil_service and tires key, plus only elec.battery. */
export function isQuickServiceKey(key: string): boolean {
  const s = byKey[key];
  if (!s || s.experimental) return false;
  return s.domainKey === "oil_service" || s.domainKey === "tires" || s.key === "elec.battery";
}

/** Offered quick keys that fit this vehicle kind. Null/unknown kind keeps every quick key. */
export function quickServiceKeysFor(offered: readonly string[] | null | undefined, kind?: string | null): string[] {
  if (!offered) return [];
  const seen = new Set<string>();
  const out: string[] = [];
  for (const key of offered) {
    if (seen.has(key) || !isQuickServiceKey(key)) continue;
    const s = byKey[key];
    if (kind && s.vehicleKinds.length > 0 && !s.vehicleKinds.includes(kind)) continue;
    seen.add(key);
    out.push(key);
  }
  return out;
}

export function hasQuickServices(offered: readonly string[] | null | undefined): boolean {
  return !!offered?.some((k) => isQuickServiceKey(k));
}

export type IntakeMode = "quick" | "full";

/**
 * Which intake button is primary. `auto` (and any unknown value): quick only when every known
 * offered service is a quick key; otherwise full, with quick as the second button when the shop has one.
 * Legacy shops with no offered list stay on full intake alone.
 */
export function intakeButtons(
  primaryIntake: string | null | undefined,
  offered: readonly string[] | null | undefined,
): { primary: IntakeMode; secondary?: IntakeMode } {
  const quick = hasQuickServices(offered);
  if (primaryIntake === "quick") return { primary: "quick", secondary: "full" };
  if (primaryIntake === "full") return quick ? { primary: "full", secondary: "quick" } : { primary: "full" };
  if (!offered || !quick) return { primary: "full" };
  if (offered.some((k) => byKey[k] && !isQuickServiceKey(k))) return { primary: "full", secondary: "quick" };
  return { primary: "quick", secondary: "full" };
}
