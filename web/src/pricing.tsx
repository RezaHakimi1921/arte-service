import type { ReactNode } from "react";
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

/** Shared pricing board: duration chips, free/core/full columns, comparison table (doc 49 §7). */
export function PricingBoard({
  packages,
  comparison,
  months,
  onMonths,
  cta,
}: {
  packages: PricingPackage[];
  comparison: ComparisonRow[];
  months: number;
  onMonths: (m: number) => void;
  cta: (pkg: PricingPackage | null, column: "free" | "core" | "full") => { href?: string; label: string; onClick?: () => void };
}) {
  const core = packageFor(packages, months, CORE_KEY);
  const full = packageFor(packages, months, FULL_KEY);

  return (
    <div className="pricing-board">
      <div className="chips" role="tablist" aria-label="مدت اشتراک">
        {PRICING_MONTHS.map((m) => (
          <button key={m} type="button" role="tab" aria-selected={months === m}
            className={`chip-button${months === m ? " active" : ""}`} onClick={() => onMonths(m)}>
            {formatNumber(m)} ماهه
          </button>
        ))}
      </div>

      <div className="pricing-columns">
        <PriceColumn
          title="رایگان"
          badge="۱۵ پرونده"
          body={<p className="muted small">تا {formatNumber(15)} پرونده رایگان؛ نظرسنجی فعال.</p>}
          action={cta(null, "free")}
        />
        <PriceColumn
          title="پایه"
          badge={core ? null : "قیمت به‌زودی"}
          body={core ? <PaidBody pkg={core} /> : <p className="muted small">برای قیمت تماس بگیرید.</p>}
          action={cta(core, "core")}
          featured={false}
        />
        <PriceColumn
          title="کامل"
          badge={full ? "پایه + رسانه و نظرسنجی" : "قیمت به‌زودی"}
          body={full ? <PaidBody pkg={full} /> : <p className="muted small">برای قیمت تماس بگیرید.</p>}
          action={cta(full, "full")}
          featured
        />
      </div>

      {comparison.length > 0 && (
        <>
          <h3 className="pricing-compare-title">مقایسه امکانات</h3>
          <div className="pricing-compare-wrap">
            <table className="pricing-compare">
              <thead>
                <tr>
                  <th scope="col">امکان</th>
                  <th scope="col">رایگان</th>
                  <th scope="col">پایه</th>
                  <th scope="col">کامل</th>
                </tr>
              </thead>
              <tbody>
                {comparison.map((r) => (
                  <tr key={r.id}>
                    <th scope="row">{r.title}</th>
                    <td>{cell(r.freeValue)}</td>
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
  );
}

function PaidBody({ pkg }: { pkg: PricingPackage }) {
  const monthly = Math.round(pkg.finalPriceRials / pkg.months);
  const free = freeMonthsLabel(pkg.freeMonths);
  return (
    <div className="price-body">
      {pkg.discountPercent > 0 && (
        <>
          <p className="price-list font-num"><s>{toman(pkg.listPriceRials)}</s></p>
          <p className="price-discount muted small">{formatNumber(pkg.discountPercent)}٪ تخفیف</p>
        </>
      )}
      <p className="price-final font-num"><strong>{toman(pkg.finalPriceRials)}</strong></p>
      <p className="muted small">ماهی {toman(monthly)}</p>
      {free && <p className="plan-saving small">{free}</p>}
    </div>
  );
}

function PriceColumn({ title, badge, body, action, featured }: {
  title: string; badge: string | null; body: ReactNode;
  action: { href?: string; label: string; onClick?: () => void }; featured?: boolean;
}) {
  return (
    <article className={`price-column${featured ? " featured" : ""}`}>
      <h3>{title}</h3>
      {badge && <p className="muted small">{badge}</p>}
      {body}
      {action.href ? (
        <a className={featured ? "button primary block" : "button secondary block"} href={action.href}>{action.label}</a>
      ) : (
        <button type="button" className={featured ? "primary block" : "secondary block"} onClick={action.onClick}>{action.label}</button>
      )}
    </article>
  );
}

function cell(value: string) {
  if (value === "✓") return <span className="compare-yes" aria-label="دارد">✓</span>;
  if (value === "✗") return <span className="compare-no" aria-label="ندارد">✗</span>;
  return <span className="font-num">{value}</span>;
}
