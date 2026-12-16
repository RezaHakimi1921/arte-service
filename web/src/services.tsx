import { useEffect, useMemo, useState } from "react";
import { formatNumber, toLatinDigits } from "./ui";
import { serviceCategoriesFor } from "./vehicles";
import {
  BUSINESS_TYPE_OPTIONS,
  CATALOG_DOMAINS,
  CATALOG_SERVICES,
  domainsForBusinessType,
  filterServiceCategories,
  profileSummary,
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

const domainByKey = Object.fromEntries(CATALOG_DOMAINS.map((d) => [d.key, d]));
const catalogServiceByKey = Object.fromEntries(CATALOG_SERVICES.map((s) => [s.key, s]));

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

  const selectedDomains = useMemo(() => {
    const fromKeys = new Set(value.map((k) => catalogServiceByKey[k]?.domainKey).filter(Boolean) as string[]);
    return fromKeys;
  }, [value]);

  const [domains, setDomains] = useState<Set<string>>(() => {
    if (selectedDomains.size > 0) return new Set(selectedDomains);
    return new Set(catalogDomains.map((d) => d.key));
  });
  const [q, setQ] = useState("");

  useEffect(() => {
    setDomains((prev) => {
      const allowed = new Set(catalogDomains.map((d) => d.key));
      const next = new Set([...prev].filter((k) => allowed.has(k)));
      if (selectedDomains.size > 0) {
        for (const k of selectedDomains) if (allowed.has(k)) next.add(k);
      }
      if (next.size === 0) return new Set(allowed);
      return next;
    });
  }, [catalogDomains, selectedDomains]);

  const norm = (x: string) => toLatinDigits(x).replace(/[‌\s]/g, "").replace(/ي/g, "ی").replace(/ك/g, "ک");
  const query = q.trim();
  const searching = query.length > 0;

  const visibleDomains = searching
    ? catalogDomains.filter((d) => {
        if (norm(d.titleFa).includes(norm(query))) return true;
        return catalogServices.some((s) => s.domainKey === d.key && (norm(s.titleFa).includes(norm(query)) || s.key.includes(query)));
      })
    : catalogDomains;

  const activeDomains = searching ? new Set(visibleDomains.map((d) => d.key)) : domains;

  const shownServices = useMemo(() => {
    let list = catalogServices;
    if (!searching && domains.size > 0) list = list.filter((s) => domains.has(s.domainKey));
    if (searching) {
      list = list.filter((s) =>
        activeDomains.has(s.domainKey)
        && (norm(s.titleFa).includes(norm(query))
          || norm(domainByKey[s.domainKey]?.titleFa ?? "").includes(norm(query))
          || s.key.includes(query)));
    }
    return list;
  }, [searching, domains, query, activeDomains, catalogServices]);

  const toggleDomain = (key: string) => {
    setDomains((prev) => {
      const next = new Set(prev);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  };

  const toggleService = (key: string) => onChange(value.includes(key) ? value.filter((x) => x !== key) : [...value, key]);

  return (
    <div className={`service-picker offered-catalog${invalid ? " invalid" : ""}`} id={id}>
      {value.length > 0 && (
        <div className="tags" aria-label="خدمات انتخاب‌شده">
          {value.map((key) => {
            const s = catalogServiceByKey[key];
            if (!s) return null;
            return (
              <button type="button" key={key} className="tag" onClick={() => toggleService(key)} aria-label={`حذف ${s.titleFa}`}>
                {s.titleFa} <span aria-hidden="true">×</span>
              </button>
            );
          })}
        </div>
      )}
      <div className="offered-catalog-toolbar">
        <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="جستجوی حوزه یا خدمت…" aria-label="جستجوی حوزه یا خدمت" />
        {value.length > 0 && (
          <button type="button" className="link small" onClick={() => { onChange([]); setDomains(new Set()); }}>
            پاک کردن انتخاب
          </button>
        )}
      </div>
      {!searching && (
        <div className="checks offered-domains" role="group" aria-label="حوزه‌های کاری (چند انتخابی)">
          {catalogDomains.map((d) => (
            <label key={d.key} className={`check-chip${domains.has(d.key) ? " on" : ""}`}>
              <input type="checkbox" checked={domains.has(d.key)} onChange={() => toggleDomain(d.key)} />
              <span className="box" aria-hidden="true">{domains.has(d.key) ? "✓" : ""}</span>
              <span className="offered-domain-label">
                {d.titleFa}
                {d.experimental && <ExpBadge />}
              </span>
            </label>
          ))}
        </div>
      )}
      {!searching && domains.size === 0 && (
        <p className="hint">برای دیدن فهرست خدمات، یک یا چند حوزه را انتخاب کنید؛ یا جستجو کنید.</p>
      )}
      <div className="checks" role="group" aria-label="خدمات ارائه‌شده (چند انتخابی)">
        {shownServices.map((s) => {
          const d = domainByKey[s.domainKey];
          return (
            <label key={s.key} className={`check-chip${value.includes(s.key) ? " on" : ""}`}>
              <input type="checkbox" checked={value.includes(s.key)} onChange={() => toggleService(s.key)} />
              <span className="box" aria-hidden="true">{value.includes(s.key) ? "✓" : ""}</span>
              <span className="offered-domain-label">
                <span className="muted small">{d?.titleFa} · </span>
                {s.titleFa}
                {(d?.experimental || s.experimental) && <ExpBadge />}
              </span>
            </label>
          );
        })}
        {shownServices.length === 0 && !searching && domains.size > 0 && <p className="muted small">در حوزه‌های انتخاب‌شده خدمتی نیست.</p>}
        {shownServices.length === 0 && searching && <p className="muted small">موردی با این عبارت پیدا نشد.</p>}
      </div>
      <p className="profile-summary" role="status">{profileSummary(value)}</p>
    </div>
  );
}
