import { useCallback, useEffect, useState } from "react";
import { api, ApiError } from "./api";
import { useFeedback } from "./feedback";
import { Skeleton } from "./design";
import { BottomSheet, SheetOption } from "./sheet";
import { formatNumber } from "./ui";
import { SMS_PATTERNS } from "./smsTexts";

const faDateTime = new Intl.DateTimeFormat("fa-IR-u-ca-persian", {
  month: "long", day: "numeric", hour: "2-digit", minute: "2-digit",
});

export type SmsAlert = "none" | "low" | "empty";

export type SmsQueueSummary = {
  queued: number;
  sending: number;
  alert: SmsAlert;
  wallet: { parts: number; salePricePerPartRial: number; valueRial: number };
};

export type SmsQueueRow = {
  id: string;
  caseId: string | null;
  caseNumber: number | null;
  messageKey: string;
  mobileMasked: string;
  status: string;
  lastError: string | null;
  createdAt: string;
};

export type SmsCancelledRow = {
  id: string;
  caseId: string | null;
  caseNumber: number | null;
  messageKey: string;
  mobileMasked: string;
  cancelledAt: string;
  purgeAt: string;
  cancelledByName: string | null;
};

const KEY_TITLE: Record<string, string> = Object.fromEntries(
  SMS_PATTERNS.map((p) => [p.key, p.title]),
);

export function smsMessageTitle(key: string) {
  return KEY_TITLE[key] ?? key;
}

function caseLabel(row: { caseNumber: number | null }) {
  return row.caseNumber != null ? `CASE-${row.caseNumber}` : "—";
}

/** Case timeline / SMS card: queued credit vs hard failure. */
export function smsSendState(sent: boolean, error: unknown): {
  className: "ok" | "pending" | "bad";
  label: string;
} {
  if (sent) return { className: "ok", label: "✓ ارسال شد" };
  const code = String(error ?? "");
  if (code === "queue_cancelled") {
    return { className: "bad", label: "از صف پاک شد" };
  }
  if (code === "queued_no_credit" || code === "insufficient_credit") {
    return { className: "pending", label: "در صف" };
  }
  const reason = ({
    template_not_configured: "الگو تنظیم نشده",
    skipped_no_credit: "شارژ کافی نبود",
    skipped_license: "پرونده رایگان تمام شد",
    outside_sending_hours: "خارج از ساعت ارسال",
    smartx_not_accepted: "سرویس‌دهنده نپذیرفت",
    provider_not_accepted: "سرویس‌دهنده نپذیرفت",
  } as Record<string, string>)[code] ?? "ارسال نشد";
  return { className: "bad", label: reason };
}

export function isSmsAlarmRole(role: string) {
  return role === "owner" || role === "supervisor";
}

function SmsQueueTable({
  rows,
  mode,
  busyCancel,
  onCancel,
}: {
  rows: SmsQueueRow[] | SmsCancelledRow[];
  mode: "queue" | "cancelled";
  busyCancel?: string | null;
  onCancel?: (id: string) => void;
}) {
  return (
    <div className="sms-queue-table-wrap">
      <table className="sms-queue-table">
        <thead>
          <tr>
            <th scope="col">نوع</th>
            <th scope="col">پرونده</th>
            <th scope="col">موبایل</th>
            <th scope="col">زمان</th>
            {mode === "queue" ? <th scope="col">عمل</th> : <th scope="col">پاک‌کننده</th>}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id} className={mode === "cancelled" ? "cancelled" : undefined}>
              <td>{smsMessageTitle(row.messageKey)}</td>
              <td className="font-num">{caseLabel(row)}</td>
              <td dir="ltr" className="font-num">{row.mobileMasked}</td>
              <td className="muted small">
                {faDateTime.format(new Date(
                  mode === "queue" ? (row as SmsQueueRow).createdAt : (row as SmsCancelledRow).cancelledAt,
                ))}
              </td>
              {mode === "queue" ? (
                <td>
                  <button
                    type="button"
                    className="link danger"
                    disabled={busyCancel === row.id}
                    aria-busy={busyCancel === row.id}
                    onClick={() => onCancel?.(row.id)}
                  >
                    {busyCancel === row.id ? "…" : "حذف"}
                  </button>
                </td>
              ) : (
                <td className="muted small">{(row as SmsCancelledRow).cancelledByName ?? "—"}</td>
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

/** Header alarm: yellow under 10k toman, red at zero. Hidden when balance is fine. */
export function SmsCreditAlarm({
  role,
  canCharge,
  onOpenCharge,
}: {
  role: string;
  canCharge: boolean;
  onOpenCharge: () => void;
}) {
  const { notify } = useFeedback();
  const [summary, setSummary] = useState<SmsQueueSummary | null>(null);
  const [open, setOpen] = useState(false);
  const [queue, setQueue] = useState<SmsQueueRow[] | null>(null);
  const [busyCancel, setBusyCancel] = useState<string | null>(null);
  const [confirmId, setConfirmId] = useState<string | null>(null);

  const loadSummary = useCallback(() => {
    if (!isSmsAlarmRole(role)) return;
    api<SmsQueueSummary>("/api/v1/sms/queue/summary")
      .then(setSummary)
      .catch(() => setSummary(null));
  }, [role]);

  useEffect(() => {
    loadSummary();
    const onFocus = () => loadSummary();
    window.addEventListener("focus", onFocus);
    const t = window.setInterval(loadSummary, 60_000);
    return () => {
      window.removeEventListener("focus", onFocus);
      window.clearInterval(t);
    };
  }, [loadSummary]);

  async function openSheet() {
    setOpen(true);
    setQueue(null);
    try {
      const [s, rows] = await Promise.all([
        api<SmsQueueSummary>("/api/v1/sms/queue/summary"),
        api<SmsQueueRow[]>("/api/v1/sms/queue"),
      ]);
      setSummary(s);
      setQueue(rows);
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "صف پیامک خوانده نشد", "error");
      setOpen(false);
    }
  }

  async function cancelOne(id: string) {
    setBusyCancel(id);
    try {
      await api("/api/v1/sms/queue/cancel", { body: { ids: [id] } });
      notify("از صف ارسال برداشته شد");
      const [s, rows] = await Promise.all([
        api<SmsQueueSummary>("/api/v1/sms/queue/summary"),
        api<SmsQueueRow[]>("/api/v1/sms/queue"),
      ]);
      setSummary(s);
      setQueue(rows);
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "حذف از صف انجام نشد", "error");
    } finally {
      setBusyCancel(null);
      setConfirmId(null);
    }
  }

  // Always show for owner/supervisor so they can open charge + queue even when balance is fine.
  if (!isSmsAlarmRole(role) || !summary) return null;

  const waiting = summary.queued + summary.sending;
  const alert = summary.alert;
  const tone = alert === "empty" ? "empty" : alert === "low" ? "low" : "ok";
  const toman = Math.round(summary.wallet.valueRial / 10);
  const aria = waiting > 0
    ? `${waiting} پیامک در صف`
    : alert === "empty"
      ? "شارژ پیامک تمام شده"
      : alert === "low"
        ? "شارژ پیامک کم است"
        : "شارژ و صف پیامک";

  return (
    <>
      <button
        type="button"
        className={`icon-button tb-button sms-alarm sms-alarm-mail sms-alarm-${tone}`}
        aria-label={aria}
        onClick={() => void openSheet()}
      >
        <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
          <rect x="3" y="5" width="18" height="14" rx="2" />
          <path d="m3 7 9 7 9-7" />
        </svg>
        {waiting > 0 && <span className="sms-alarm-badge">{formatNumber(waiting)}</span>}
      </button>

      <BottomSheet open={open} title="شارژ و صف پیامک" onClose={() => { setOpen(false); setConfirmId(null); }}>
        <div className="card" style={{ marginBottom: "var(--sp-3)" }}>
          <p>
            <span className="muted">موجودی:</span>{" "}
            <strong className="font-num">{formatNumber(summary.wallet.parts)}</strong> پارت
            <span className="muted small"> · حدود {formatNumber(toman)} تومان</span>
          </p>
          {alert === "empty" && (
            <p className="muted small sms-alarm-hint-empty">
              اعتبار پیامک صفر است؛ پیامک‌های جدید در صف می‌مانند.
            </p>
          )}
          {alert === "low" && (
            <p className="muted small sms-alarm-hint-low">
              اعتبار کمتر از ۱۰٬۰۰۰ تومان است؛ به‌زودی شارژ کنید.
            </p>
          )}
          {waiting > 0 && (
            <p className="muted small">
              <span className="font-num">{formatNumber(waiting)}</span> پیامک در صف ارسال
            </p>
          )}
        </div>

        {!queue ? (
          <Skeleton />
        ) : queue.length === 0 ? (
          <p className="muted small empty-hint">پیامکی در صف نیست.</p>
        ) : (
          <SmsQueueTable rows={queue} mode="queue" busyCancel={busyCancel} onCancel={(id) => setConfirmId(id)} />
        )}

        {canCharge ? (
          <SheetOption
            label="رفتن به شارژ پیامک"
            tone="primary"
            onClick={() => {
              setOpen(false);
              onOpenCharge();
            }}
          />
        ) : (
          <p className="hint">برای ثبت سفارش شارژ از مالک بخواهید.</p>
        )}
      </BottomSheet>

      <BottomSheet open={confirmId != null} title="حذف از صف" onClose={() => !busyCancel && setConfirmId(null)}>
        <p className="muted small">این پیامک از صف حذف شود؟</p>
        <SheetOption
          label={busyCancel ? "در حال حذف…" : "بله، حذف شود"}
          tone="danger"
          disabled={!!busyCancel}
          onClick={() => confirmId && void cancelOne(confirmId)}
        />
        <SheetOption label="انصراف" disabled={!!busyCancel} onClick={() => setConfirmId(null)} />
      </BottomSheet>
    </>
  );
}

/** Queue + cancelled sections for SmsCreditPage. */
export function SmsQueueSections({ canManageQueue }: { canManageQueue: boolean }) {
  const { notify } = useFeedback();
  const [queue, setQueue] = useState<SmsQueueRow[] | null>(null);
  const [cancelled, setCancelled] = useState<SmsCancelledRow[] | null>(null);
  const [busyCancel, setBusyCancel] = useState<string | null>(null);
  const [confirmId, setConfirmId] = useState<string | null>(null);

  const reload = useCallback(() => {
    if (!canManageQueue) {
      setQueue([]);
      setCancelled([]);
      return;
    }
    api<SmsQueueRow[]>("/api/v1/sms/queue").then(setQueue).catch(() => setQueue([]));
    api<SmsCancelledRow[]>("/api/v1/sms/queue/cancelled").then(setCancelled).catch(() => setCancelled([]));
  }, [canManageQueue]);

  useEffect(() => { reload(); }, [reload]);

  async function cancelOne(id: string) {
    setBusyCancel(id);
    try {
      await api("/api/v1/sms/queue/cancel", { body: { ids: [id] } });
      notify("از صف ارسال برداشته شد");
      reload();
    } catch (e) {
      notify(e instanceof ApiError ? e.message : "حذف از صف انجام نشد", "error");
    } finally {
      setBusyCancel(null);
      setConfirmId(null);
    }
  }

  if (!canManageQueue) return null;

  return (
    <>
      <h3>پیامک‌های در صف</h3>
      <div className="card">
        {!queue ? (
          <Skeleton />
        ) : queue.length === 0 ? (
          <p className="muted small">پیامکی منتظر شارژ نیست.</p>
        ) : (
          <SmsQueueTable rows={queue} mode="queue" busyCancel={busyCancel} onCancel={(id) => setConfirmId(id)} />
        )}
      </div>

      <h3>پاک‌شده‌ها (تا ۷ روز)</h3>
      <div className="card">
        {!cancelled ? (
          <Skeleton />
        ) : cancelled.length === 0 ? (
          <p className="muted small">پیامکی از صف پاک نشده است.</p>
        ) : (
          <SmsQueueTable rows={cancelled} mode="cancelled" />
        )}
      </div>

      <BottomSheet open={confirmId != null} title="حذف از صف" onClose={() => !busyCancel && setConfirmId(null)}>
        <p className="muted small">این پیامک از صف حذف شود؟</p>
        <SheetOption
          label={busyCancel ? "در حال حذف…" : "بله، حذف شود"}
          tone="danger"
          disabled={!!busyCancel}
          onClick={() => confirmId && void cancelOne(confirmId)}
        />
        <SheetOption label="انصراف" disabled={!!busyCancel} onClick={() => setConfirmId(null)} />
      </BottomSheet>
    </>
  );
}