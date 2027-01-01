import { useEffect, useState, type ReactNode } from "react";
import { api, ApiError } from "./api";
import { Badge, Skeleton } from "./design";
import { useFeedback } from "./feedback";
import { clearDraft, draftSavedAt, loadDraft } from "./draft";
import { formatNumber } from "./ui";
import type { VehicleKind } from "./vehicles";

/** Intake boxes (doc 66 §4): numbered sections, the new-customer box and «how did you find us». */

export type CustomerFull = {
  id: string; fullName: string | null; acquisitionSource: string | null;
  assets: { id: string; title: string; identifier: string | null; kind?: VehicleKind | string }[];
};

/** One customer by the full mobile number; null when not registered yet. Open to anyone who may register a vehicle. */
export async function lookupCustomer(mobile: string): Promise<CustomerFull | null> {
  try {
    return await api<CustomerFull>(`/api/v1/customers/lookup?mobile=${mobile}`);
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) return null;
    throw e;
  }
}

export function useSources() {
  const [sources, setSources] = useState<string[] | null>(null);
  useEffect(() => { api<{ items: string[] }>("/api/v1/acquisition-sources").then((r) => setSources(r.items)).catch(() => setSources([])); }, []);
  return sources;
}

export function SourceChips({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const sources = useSources();
  if (sources === null) return <Skeleton variant="lines" count={2} label="در حال بارگذاری راه‌های آشنایی" />;
  return (
    <div className="source-grid" role="group" aria-label="راه آشنایی">
      {sources.map((s) => (
        <button type="button" key={s} aria-pressed={value === s} className={`source-option${value === s ? " on" : ""}`}
          onClick={() => onChange(value === s ? "" : s)}>{s}</button>
      ))}
    </div>
  );
}

/** A section with a step number («۱.۲») instead of an icon. */
export function StepSection({ no, title, badge, tone, children }: {
  no: string; title: string; badge?: ReactNode; tone?: "current" | "pending"; children?: ReactNode;
}) {
  return (
    <section className={`intake-section${tone ? ` ${tone}` : ""}`}>
      <header>
        <span className="step-no font-num" aria-hidden="true">{no}</span>
        <h3>{title}</h3>
        {badge}
      </header>
      {children}
    </section>
  );
}

/** A finished part, folded to one line with «تغییر». */
export function DoneSection({ label, value, onEdit }: { label: string; value: ReactNode; onEdit: () => void }) {
  return (
    <section className="intake-section done-row">
      <span className="step-no done" aria-hidden="true">✓</span>
      <span className="done-text"><span className="label">{label}</span><strong>{value}</strong></span>
      <button type="button" className="link" onClick={onEdit}>تغییر</button>
    </section>
  );
}

/** Returning customer: show the source, or ask for it once. */
export function CustomerSource({ customerId, value, onSaved }: { customerId: string; value: string | null; onSaved: (v: string) => void }) {
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const { notify } = useFeedback();

  async function save(source: string) {
    if (!source || busy) return;
    setBusy(true);
    try {
      await api(`/api/v1/customers/${customerId}/source`, { method: "PUT", body: { source } });
      onSaved(source);
      setEditing(false);
      notify("راه آشنایی ثبت شد");
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "خطا در ذخیره", "error");
    } finally {
      setBusy(false);
    }
  }

  if (!editing) {
    return (
      <div className={`source-strip${value ? "" : " missing"}`}>
        <span>{value ? <>راه آشنایی: <strong>{value}</strong></> : "راه آشنایی هنوز ثبت نشده"}</span>
        <button type="button" className="link" onClick={() => setEditing(true)}>{value ? "ویرایش" : "ثبت"}</button>
      </div>
    );
  }
  return (
    <div className="field" aria-busy={busy}>
      <span className="label">چطور با ما آشنا شدید؟</span>
      <SourceChips value={value ?? ""} onChange={(v) => { if (v) void save(v); else setEditing(false); }} />
      <button type="button" className="link" onClick={() => setEditing(false)}>انصراف</button>
    </div>
  );
}

export const NewBadge = () => <Badge tone="warn">مشتری جدید</Badge>;

const STEP_NAMES = ["مشتری و وسیله", "شرح پذیرش", "بازبینی"];

const ago = (at: number) => {
  const min = Math.floor((Date.now() - at) / 6e4);
  if (min < 1) return "همین الان";
  if (min < 60) return `${formatNumber(min)} دقیقه پیش`;
  if (min < 1440) return `${formatNumber(Math.floor(min / 60))} ساعت پیش`;
  return `${formatNumber(Math.floor(min / 1440))} روز پیش`;
};

/** Home: the unfinished intake with who, what and how far. */
export function DraftCard({ scope, onContinue, onDiscarded }: { scope: string; onContinue: () => void; onDiscarded: () => void }) {
  const draft = loadDraft<{ customerName?: string; mobile?: string; brand?: string; model?: string; step?: number }>(scope);
  const at = draftSavedAt(scope);
  if (!draft || !at) return null;
  const step = draft.step === 2 || draft.step === 3 ? draft.step : 1;
  const vehicle = [draft.brand, draft.model].filter(Boolean).join(" ");
  return (
    <section className="intake-section draft-card" aria-label="پذیرش نیمه‌کاره">
      <header>
        <h3>پذیرش نیمه‌کاره</h3>
        <span className="muted small">{ago(at)}</span>
      </header>
      <p><strong>{draft.customerName || draft.mobile || "بدون نام"}</strong>{vehicle && <span className="muted"> · {vehicle}</span>}</p>
      <div className="draft-progress" aria-hidden="true">{[1, 2, 3].map((n) => <span key={n} className={n <= step ? "on" : ""} />)}</div>
      <p className="muted small">مرحله {formatNumber(step)} از ۳ · {STEP_NAMES[step - 1]}</p>
      <button type="button" className="primary block" onClick={onContinue}>ادامه‌ی پذیرش</button>
      <button type="button" className="link danger" onClick={() => { clearDraft(scope); onDiscarded(); }}>پاک کردن پیش‌نویس</button>
      <p className="hint">پیش‌نویس فقط روی همین گوشی و تا ۳ روز می‌ماند.</p>
    </section>
  );
}

/** Settings: the shop's own list of «how did you find us» choices. */
export function SourceSettings() {
  const loaded = useSources();
  const [items, setItems] = useState<string[] | null>(null);
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [editing, setEditing] = useState<{ from: string; to: string } | null>(null);
  const { notify } = useFeedback();
  const list = items ?? loaded;

  async function save(next: string[], rename?: { from: string; to: string }) {
    setBusy(true);
    try {
      const r = await api<{ items: string[] }>("/api/v1/settings/acquisition-sources", { method: "PUT", body: { items: next, renameFrom: rename?.from, renameTo: rename?.to } });
      setItems(r.items);
      setText("");
      setEditing(null);
      notify("ذخیره شد");
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "خطا در ذخیره", "error");
    } finally {
      setBusy(false);
    }
  }

  if (list === null) return <Skeleton variant="rows" count={4} />;
  return (
    <>
      <div className="settings-list">
        {list.map((s) => editing?.from === s ? (
          <form key={s} className="settings-row static source-edit" onSubmit={(e) => {
            e.preventDefault();
            const to = editing.to.trim();
            if (!to || to === s) { setEditing(null); return; }
            if (list.includes(to)) { notify("این گزینه از قبل هست.", "error"); return; }
            void save(list.map((x) => (x === s ? to : x)), { from: s, to });
          }}>
            <input aria-label={`نام تازه برای ${s}`} value={editing.to} maxLength={60} autoFocus onChange={(e) => setEditing({ from: s, to: e.target.value })} />
            <button type="submit" className="primary" disabled={busy} aria-busy={busy}>ذخیره</button>
            <button type="button" className="link" onClick={() => setEditing(null)}>انصراف</button>
          </form>
        ) : (
          <div key={s} className="settings-row static">
            <span className="settings-row-text"><span>{s}</span></span>
            <button type="button" className="link" disabled={busy} onClick={() => setEditing({ from: s, to: s })}>ویرایش</button>
            <button type="button" className="link danger" disabled={busy || list.length < 2} onClick={() => void save(list.filter((x) => x !== s))}>حذف</button>
          </div>
        ))}
      </div>
      <form className="field" onSubmit={(e) => { e.preventDefault(); if (text.trim()) void save([...list, text.trim()]); }}>
        <label className="field"><span className="label">گزینه‌ی جدید</span>
          <input value={text} onChange={(e) => setText(e.target.value)} maxLength={60} />
        </label>
        <button type="submit" className="primary block" disabled={busy || !text.trim()} aria-busy={busy}>{busy ? "در حال ذخیره…" : "افزودن"}</button>
      </form>
    </>
  );
}
