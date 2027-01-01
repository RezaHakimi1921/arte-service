import { useEffect, useMemo, useState } from "react";
import { formatNumber, toLatinDigits } from "./ui";
import { serviceCategoriesFor } from "./vehicles";
import {
  BUSINESS_TYPE_OPTIONS,
  domainsForBusinessType,
  filterServiceCategories,
  servicesForBusinessType,
} from "./serviceCatalog";

/** Five large cards for choosing business type (doc 62 §4.3). */
export function BusinessTypeCards({
  value, onChange, invalid, id,
}: {
  value: string; onChange: (key: string) => void; invalid?: boolean; id?: string;
}) {
  return (
    <div className={`business-type-cards${invalid ? " invalid" : ""}`} id={id} role="radiogroup" aria-label="نوع کسب‌وکار">
      {BUSINESS_TYPE_OPTIONS.map((t) => (
        <button
          key={t.key}
          type="button"
          role="radio"
          aria-checked={value === t.key}
          className={`business-type-card${value === t.key ? " on" : ""}`}
          onClick={() => onChange(t.key)}
        >
          <strong>{t.label}</strong>
          <span className="muted small">{t.hint}</span>
        </button>
      ))}
    </div>
  );
}

/**
 * Multi-select for requested services, from the categorised list only (no free text):
 * search across every category, browse by category, tick as many as needed, remove from the tags.
 */
export function ServicePicker({
  value, onChange, kind, custom, offeredServiceKeys,
}: {
  value: string[]; onChange: (v: string[]) => void; kind?: string | null;
  custom?: { name: string; services: string[] }[] | null;
  offeredServiceKeys?: string[] | null;
}) {
  const raw = custom && custom.length > 0 ? custom : serviceCategoriesFor(kind);
  const categories = filterServiceCategories(raw, offeredServiceKeys, kind);
  const all = categories.flatMap((c) => c.services);
  const [category, setCategory] = useState(categories[0]?.name ?? "");
  const [q, setQ] = useState("");
  useEffect(() => {
    if (categories.length > 0 && !categories.some((c) => c.name === category)) setCategory(categories[0].name);
  }, [categories, category]);

  if (categories.length === 0) {
    return (
      <p className="muted small">
        با پروفایل کاری فعلی برای این نوع وسیله خدمتی در فهرست پذیرش نیست. از تنظیمات ← «خدمات» حوزه‌های خود را تنظیم کنید.
      </p>
    );
  }
  const toggle = (s: string) => onChange(value.includes(s) ? value.filter((x) => x !== s) : [...value, s]);
  const norm = (x: string) => toLatinDigits(x).replace(/[‌\s]/g, "").replace(/ي/g, "ی").replace(/ك/g, "ک");
  const searching = q.trim().length > 0;
  const shown = searching
    ? all.filter((s) => norm(s).includes(norm(q.trim())))
    : (categories.find((c) => c.name === category) ?? categories[0]).services;

  return (
    <div className="service-picker">
      {value.length > 0 && (
        <div className="tags" aria-label="خدمات انتخاب‌شده">
          {value.map((s) => (
            <button type="button" key={s} className="tag" onClick={() => toggle(s)} aria-label={`حذف ${s}`}>
              {s} <span aria-hidden="true">×</span>
            </button>
          ))}
        </div>
      )}
      <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="جستجوی خدمت (مثلاً لنت، روغن)" aria-label="جستجوی خدمت" />
      {!searching && (
        <div className="category-tabs" role="tablist" aria-label="دسته خدمات">
          {categories.map((c) => {
            const picked = c.services.filter((s) => value.includes(s)).length;
            return (
              <button type="button" key={c.name} role="tab" aria-selected={category === c.name}
                className={`category-tab${category === c.name ? " on" : ""}`} onClick={() => setCategory(c.name)}>
                {c.name}{picked > 0 && <span className="count font-num">{formatNumber(picked)}</span>}
              </button>
            );
          })}
        </div>
      )}
      <div className="checks" role="group" aria-label="خدمات (چند انتخابی)">
        {shown.map((s) => (
          <label key={s} className={`check-chip${value.includes(s) ? " on" : ""}`}>
            <input type="checkbox" checked={value.includes(s)} onChange={() => toggle(s)} />
            <span className="box" aria-hidden="true">{value.includes(s) ? "✓" : ""}</span>
            {s}
          </label>
        ))}
        {shown.length === 0 && <p className="muted small">خدمتی با این نام در فهرست نیست.</p>}
      </div>
      <p className="hint">چند خدمت را می‌توانید با هم انتخاب کنید.</p>
    </div>
  );
}


function ExpBadge() {
  return <span className="badge warn catalog-exp">آزمایشی</span>;
}

/**
 * Platform catalog: pick service keys at signup or in settings.
 * When `businessType` is set, only that type's domains are shown; experimental domains stay hidden.
 */
export function OfferedServicesPicker({
  value, onChange, invalid, id, businessType, hideExperimental = true,
}: {
  value: string[];
  onChange: (keys: string[]) => void;
  invalid?: boolean;
  id?: string;
  businessType?: string | null;
  hideExperimental?: boolean;
}) {
  const catalogDomains = useMemo(
    () => domainsForBusinessType(businessType, hideExperimental),
    [businessType, hideExperimental],
  );
  const catalogServices = useMemo(
    () => servicesForBusinessType(businessType, hideExperimental),
    [businessType, hideExperimental],
  );

  const [q, setQ] = useState("");
  const norm = (x: string) => toLatinDigits(x).replace(/[‌\s]/g, "").replace(/ي/g, "ی").replace(/ك/g, "ک");
  const query = norm(q.trim());
  const cards = catalogDomains.map((d) => {
    const all = catalogServices.filter((s) => s.domainKey === d.key);
    const shown = !query || norm(d.titleFa).includes(query) ? all : all.filter((s) => norm(s.titleFa).includes(query));
    return { d, all, shown, on: all.filter((s) => value.includes(s.key)).length };
  }).filter((c) => c.shown.length > 0);

  const toggleService = (key: string) => onChange(value.includes(key) ? value.filter((x) => x !== key) : [...value, key]);
  const toggleAll = (keys: string[], full: boolean) =>
    onChange(full ? value.filter((k) => !keys.includes(k)) : [...value, ...keys.filter((k) => !value.includes(k))]);

  return (
    <div className={`service-picker offered-catalog${invalid ? " invalid" : ""}`} id={id}>
      <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="جستجوی خدمت…" aria-label="جستجوی خدمت" />
      {cards.map(({ d, all, shown, on }) => (
        <section key={d.key} className={`offered-card${on > 0 ? " on" : ""}`} aria-label={d.titleFa}>
          <header>
            <h4>{d.titleFa}{d.experimental && <ExpBadge />}</h4>
            <span className="muted small">{on > 0 ? `${formatNumber(on)} از ${formatNumber(all.length)}` : "انتخاب نشده"}</span>
            <button type="button" className="link small" onClick={() => toggleAll(all.map((s) => s.key), on === all.length)}>
              {on === all.length ? "هیچ‌کدام" : "همه"}
            </button>
          </header>
          <div className="checks">
            {shown.map((s) => (
              <label key={s.key} className={`check-chip${value.includes(s.key) ? " on" : ""}`}>
                <input type="checkbox" checked={value.includes(s.key)} onChange={() => toggleService(s.key)} />
                <span className="box" aria-hidden="true">{value.includes(s.key) ? "✓" : ""}</span>
                <span className="offered-domain-label">{s.titleFa}{s.experimental && <ExpBadge />}</span>
              </label>
            ))}
          </div>
        </section>
      ))}
      {cards.length === 0 && <p className="muted small">موردی پیدا نشد.</p>}
    </div>
  );
}
