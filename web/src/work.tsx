import { useEffect, useState } from "react";
import { api } from "./api";
import { Badge, Skeleton, type Tone } from "./design";
import { caseCode } from "./labels";
import { formatNumber } from "./ui";

/** One open service and who picked it up (GET /api/v1/service-work, doc 45 §3). */
type WorkRow = {
  id: string; title: string; status: string; progressPercent: number; caseId: string; caseNumber: number;
  vehicle: string | null; plate: string | null; updatedAt: string;
  assignees: { membershipId: string; name: string | null; assignedAt: string }[];
};

const STATUS: Record<string, [string, Tone]> = {
  registered: ["ثبت‌شده", "neutral"], ready: ["آماده کار", "info"], in_progress: ["در حال انجام", "info"],
  awaiting_review: ["منتظر بررسی", "warn"], waiting_part: ["منتظر قطعه", "warn"], waiting_customer: ["منتظر مشتری", "warn"],
  paused: ["متوقف", "warn"], returned_for_fix: ["برگشت برای اصلاح", "danger"],
};

/**
 * «کارها بر اساس فرد»: every open service grouped by the person it was given to, unassigned first.
 * A technician gets the same list with only their own work («خدمت‌های من»).
 */
export function ServiceWork({ manager, onOpen }: { manager: boolean; onOpen: (caseId: string) => void }) {
  const [rows, setRows] = useState<WorkRow[] | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    api<WorkRow[]>("/api/v1/service-work").then(setRows).catch(() => setFailed(true));
  }, []);

  if (failed) return null;
  if (!rows) return <Skeleton variant="rows" count={3} label="در حال بارگذاری کارها" />;
  if (rows.length === 0) return null;

  const groups = new Map<string, { name: string; rows: WorkRow[] }>();
  for (const r of rows) {
    const people = r.assignees.length > 0 ? r.assignees : [null];
    for (const p of people) {
      const key = p?.membershipId ?? "none";
      if (!groups.has(key)) groups.set(key, { name: p ? (p.name ?? "—") : "بدون مسئول", rows: [] });
      groups.get(key)!.rows.push(r);
    }
  }
  const ordered = [...groups.entries()].sort(([a], [b]) => (a === "none" ? -1 : b === "none" ? 1 : 0));

  const row = (r: WorkRow) => {
    const [label, tone] = STATUS[r.status] ?? [r.status, "neutral" as Tone];
    return (
      <li key={`${r.id}`}>
        <button type="button" className="work-row" onClick={() => onOpen(r.caseId)}>
          <span className="work-row-top">
            <strong>{r.title}</strong>
            <Badge tone={tone}>{label}</Badge>
          </span>
          <span className="meta">
            <span dir="ltr">{caseCode(r.caseNumber)}</span>
            {r.vehicle ? ` · ${r.vehicle}` : ""}
            {r.progressPercent > 0 ? ` · ${formatNumber(r.progressPercent)}٪` : ""}
          </span>
        </button>
      </li>
    );
  };

  if (!manager) {
    return (
      <section>
        <div className="section-heading"><div><span className="section-dot primary" /><h2>خدمت‌های من</h2><small className="font-num">{formatNumber(rows.length)}</small></div></div>
        <ul className="list">{rows.map(row)}</ul>
      </section>
    );
  }

  return (
    <section>
      <div className="section-heading"><div><span className="section-dot primary" /><h2>کارها بر اساس فرد</h2><small className="font-num">{formatNumber(rows.length)}</small></div></div>
      <div className="card-stack">
        {ordered.map(([key, g]) => (
          <details key={key} className="card work-person" open={key === "none"}>
            <summary className={`svc-group-head${key === "none" ? " unassigned" : ""}`}>
              <span className="avatar" aria-hidden="true">{key === "none" ? "؟" : g.name.trim().charAt(0)}</span>
              <strong>{g.name}</strong>
              <span className="muted">({formatNumber(g.rows.length)} کار)</span>
            </summary>
            <ul className="list">{g.rows.map(row)}</ul>
          </details>
        ))}
      </div>
    </section>
  );
}
