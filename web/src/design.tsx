import type { ReactNode } from "react";

/**
 * Arte UI primitives (doc 44). One badge, one skeleton, one section heading for every screen.
 * Styles live in the «Arte UI primitives» section at the end of styles.css.
 */

export type Tone = "neutral" | "info" | "good" | "warn" | "danger";

/** Status / count pill. Always text: colour is never the only signal. */
export function Badge({ tone = "neutral", children }: { tone?: Tone; children: ReactNode }) {
  return <span className={`ui-badge${tone === "neutral" ? "" : ` ${tone}`}`}>{children}</span>;
}

/** Loading placeholder in the shape of what is coming. `variant` picks the shape. */
export function Skeleton({ variant = "cards", count = 3, label = "در حال بارگذاری" }: {
  variant?: "cards" | "rows" | "lines" | "case";
  count?: number;
  label?: string;
}) {
  const n = Array.from({ length: count }, (_, i) => i);
  return (
    <div className="skeleton" aria-busy="true" aria-live="polite" role="status" aria-label={label}>
      {variant === "case" && (
        <>
          <div className="sk-card">
            <span className="sk-line title" />
            <span className="sk-line w-60" />
            <span className="sk-block" style={{ height: 44 }} />
          </div>
          {n.map((i) => (
            <div key={i} className="sk-card">
              <span className="sk-line w-40" />
              <span className="sk-line w-80" />
            </div>
          ))}
        </>
      )}
      {variant === "cards" && n.map((i) => (
        <div key={i} className="sk-card">
          <span className="sk-line title" />
          <span className="sk-line w-80" />
          <span className="sk-line w-40" />
        </div>
      ))}
      {variant === "rows" && n.map((i) => (
        <div key={i} className="sk-row">
          <span className="sk-block avatar" />
          <span className="sk-col"><span className="sk-line w-60" /><span className="sk-line w-40" /></span>
        </div>
      ))}
      {variant === "lines" && n.map((i) => <span key={i} className={`sk-line ${i % 2 ? "w-60" : "w-80"}`} />)}
    </div>
  );
}

/** Heading row of a card section: title on the start side, one action on the end side. */
export function SectionHead({ id, title, action }: { id?: string; title: string; action?: ReactNode }) {
  return (
    <div className="ui-section-head">
      <h2 id={id}>{title}</h2>
      {action}
    </div>
  );
}
