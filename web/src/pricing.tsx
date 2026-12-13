import { useState, type ReactNode } from "react";
import { formatNumber } from "./ui";

export type PricingPackage = {
  id: string;
  name: string;
  months: number;
  productKey: string;
  listPriceRials: number;
  finalPriceRials: number;
  discountPercent: number;
  freeMonths: number | null;
};

export type ComparisonRow = {
  id: string;
  title: string;
  sortOrder: number;
  freeValue: string;
  coreValue: string;
  fullValue: string;
};

export const PRICING_MONTHS = [1, 3, 6, 9, 12] as const;
export const CORE_KEY = "core";
export const FULL_KEY = "core+media_survey";

const toman = (rials: number) => `${formatNumber(Math.round(rials / 10))} تومان`;

function freeMonthsLabel(v: number | null | undefined) {
  if (v == null || v < 0.5) return null;
  const label = Math.abs(v % 1 - 0.5) < 0.01
    ? `${formatNumber(Math.floor(v))}٫۵`
    : formatNumber(Math.round(v));
  return `معادل ${label} ماه رایگان`;
}

export function packageFor(packages: PricingPackage[], months: number, productKey: string) {
  return packages.find((p) => p.months === months && p.productKey === productKey) ?? null;
}

function savingVsMonthly(packages: PricingPackage[], months: number, key: string) {
  if (months <= 1) return null;
  const one = packageFor(packages, 1, key);
  const cur = packageFor(packages, months, key);
  if (!one || !cur) return null;
  const monthly = cur.finalPriceRials / months;
  if (monthly >= one.finalPriceRials) return null;
  return Math.round((1 - monthly / one.finalPriceRials) * 100);
}

/** Shared pricing board: duration pills, free/core/full cards, full comparison (doc 49 §7). */
export function PricingBoard({
  packages,
  comparison,
  months,
  onMonths,
  cta,
  hideFree = false,
  comparisonCollapsed = false,
}: {
  packages: PricingPackage[];
  comparison: ComparisonRow[];
  months: number;
  onMonths: (m: number) => void;
  cta: (pkg: PricingPackage | null, column: "free" | "core" | "full") => { href?: string; label: string; onClick?: () => void };
  hideFree?: boolean;
  /** When true, «مقایسه کامل» starts closed so the page stays short on phone. */
  comparisonCollapsed?: boolean;
}) {
  const core = packageFor(packages, months, CORE_KEY);
  const full = packageFor(packages, months, FULL_KEY);
  const [compareOpen, setCompareOpen] = useState(!comparisonCollapsed);

  return (
    <div className="pricing-board">
      <div className="pricing-duration-track" role="tablist" aria-label="مدت اشتراک">
        {PRICING_MONTHS.map((m) => {
          const save = savingVsMonthly(packages, m, CORE_KEY);
          return (
            <button key={m} type="button" role="tab" aria-selected={months === m}
              className={months === m ? "on" : ""} onClick={() => onMonths(m)}>
              <span>{m === 1 ? "ماهانه" : `${formatNumber(m)} ماهه`}</span>
              {save != null && save > 0 && <em>{formatNumber(save)}٪ کمتر از ماهانه</em>}
            </button>
          );
        })}
      </div>

      <div className={`pricing-columns${hideFree ? " no-free" : ""}`}>
        {!hideFree && (
          <PriceColumn
            title="رایگان"
            desc={`برای شروع کار تعمیرگاه تا ${formatNumber(15)} پرونده.`}
            body={
              <div className="price-hero">
                <strong className="font-num">۰</strong>
                <span>تومان<br /><small>تا {formatNumber(15)} پرونده</small></span>
              </div>
            }
            action={cta(null, "free")}
          />
        )}
        <PriceColumn
          title="پایه"
          desc="پذیرش، پرونده، خسارت بدون رسانه، کارکنان و حقوق."
          body={core ? <PaidBody pkg={core} /> : <p className="muted small">برای قیمت تماس بگیرید.</p>}
          action={cta(core, "core")}
        />
        <PriceColumn
          title="کامل"
          desc="همهٔ پایه به‌علاوهٔ عکس، فیلم و نظرسنجی مشتری."
          body={full ? <PaidBody pkg={full} /> : <p className="muted small">برای قیمت تماس بگیرید.</p>}
          action={cta(full, "full")}
          featured
        />
      </div>

      {comparison.length > 0 && (
        <div className="pricing-compare-block">
          <button
            type="button"
            className="pricing-compare-toggle"
            aria-expanded={compareOpen}
            onClick={() => setCompareOpen((v) => !v)}
          >
            <span className="pricing-compare-title">مقایسه کامل</span>
            <span className="muted small">{compareOpen ? "بستن" : "باز کردن"}</span>
          </button>
          {compareOpen && (
            <>
              <div className="pricing-compare-wrap">
                <table className="pricing-compare">
                  <thead>
                    <tr>
                      <th scope="col">امکان</th>
                      {!hideFree && <th scope="col">رایگان</th>}
                      <th scope="col">پایه</th>
                      <th scope="col">کامل</th>
                    </tr>
                  </thead>
                  <tbody>
                    {comparison.map((r) => (
                      <tr key={r.id}>
                        <th scope="row">{r.title}</th>
                        {!hideFree && <td>{cell(r.freeValue)}</td>}
                        <td>{cell(r.coreValue)}</td>
                        <td>{cell(r.fullValue)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <p className="muted small pricing-sms-note">شارژ پیامک جداگانه است.</p>
            </>
          )}
        </div>
      )}
    </div>
  );
}

function PaidBody({ pkg }: { pkg: PricingPackage }) {
  const periodToman = Math.round(pkg.finalPriceRials / 10);
  const monthlyToman = Math.round(periodToman / pkg.months / 1000) * 1000;
  const free = freeMonthsLabel(pkg.freeMonths);
  return (
    <div className="price-body">
      <div className="price-hero">
        <strong className="font-num">{formatNumber(periodToman)}</strong>
        <span>تومان<br /><small>{pkg.months === 1 ? "ماهانه" : `برای ${formatNumber(pkg.months)} ماه`}</small></span>
      </div>
      {pkg.months > 1 && (
        <p className="price-period muted small">
          ماهی حدود {formatNumber(monthlyToman)} تومان
          {pkg.discountPercent > 0 && (
            <> · <s className="font-num">{toman(pkg.listPriceRials)}</s> {formatNumber(pkg.discountPercent)}٪ تخفیف</>
          )}
        </p>
      )}
      {free && <p className="plan-saving small">{free}</p>}
    </div>
  );
}

function PriceColumn({ title, desc, body, action, featured }: {
  title: string; desc: string; body: ReactNode;
  action: { href?: string; label: string; onClick?: () => void }; featured?: boolean;
}) {
  return (
    <article className={`price-column${featured ? " featured" : ""}`}>
      {featured && <span className="price-suggest">پیشنهاد ما</span>}
      <h3>{title}</h3>
      <p className="muted small price-desc">{desc}</p>
      {body}
      {action.href ? (
        <a className={featured ? "button primary block on-dark" : "button secondary block"} href={action.href}>{action.label}</a>
      ) : (
        <button type="button" className={featured ? "primary block on-dark" : "secondary block"} onClick={action.onClick}>{action.label}</button>
      )}
    </article>
  );
}

function cell(value: string) {
  if (value === "✓") return <span className="compare-yes" aria-label="دارد">✓</span>;
  if (value === "✗") return <span className="compare-no" aria-label="ندارد">—</span>;
  return <span className="font-num">{value}</span>;
}
