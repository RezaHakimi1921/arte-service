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

/** Case timeline / SMS card: queued credit vs hard failure. */
export function smsSendState(sent: boolean, error: unknown): {
  className: "ok" | "pending" | "bad";
  label: string;
} {
  if (sent) return { className: "ok", label: "✓ به سرویس‌دهنده سپرده شد" };
  const code = String(error ?? "");
  if (code === "queued_no_credit" || code === "insufficient_credit") {
    return { className: "pending", label: "در صف ارسال پیامک · بعد از شارژ فرستاده می‌شود" };
  }
  const reason = ({
    template_not_configured: "الگوی این پیامک روی سرور تنظیم نشده",
    skipped_no_credit: "شارژ پیامک کافی نبود",
    skipped_license: "پرونده‌های رایگان تمام شده",
    outside_sending_hours: "خارج از ساعت ارسال",
    smartx_not_accepted: "سرویس‌دهنده نپذیرفت",
    provider_not_accepted: "سرویس‌دهنده نپذیرفت",
  } as Record<string, string>)[code] ?? "سرویس‌دهنده نپذیرفت";
  return { className: "bad", label: `! ارسال نشد · ${reason}` };
}

export function isSmsAlarmRole(role: string) {
  return role === "owner" || role === "supervisor";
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
    }
  }

  if (!isSmsAlarmRole(role) || !summary || summary.alert === "none") return null;

  const alert = summary.alert;
  const toman = Math.round(summary.wallet.valueRial / 10);
  const waiting = summary.queued + summary.sending;

  return (
    <>
      <button
        type="button"
        className={`icon-button tb-button sms-alarm sms-alarm-${alert}`}
        aria-label={alert === "empty" ? "شارژ پیامک تمام شده" : "شارژ پیامک کم است"}
        onClick={() => void openSheet()}
      >
        <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
          <path d="M12 3 2.5 20h19L12 3Zm0 5.5 5.8 10H6.2L12 8.5Z" fill="currentColor" opacity=".35" />
          <path d="M11 10h2v5h-2zm0 6h2v2h-2z" fill="currentColor" />
        </svg>
        {waiting > 0 && <span className="sms-alarm-badge">{formatNumber(waiting)}</span>}
      </button>

      <BottomSheet open={open} title="شارژ و صف پیامک" onClose={() => setOpen(false)}>
        <div className="card" style={{ marginBottom: "var(--sp-3)" }}>
          <p>
            <span className="muted">موجودی:</span>{" "}
            <strong className="font-num">{formatNumber(summary.wallet.parts)}</strong> پارت
            <span className="muted small"> · حدود {formatNumber(toman)} تومان</span>
          </p>
          <p className={`muted small sms-alarm-hint-${alert}`}>
            {alert === "empty"
              ? "اعتبار پیامک صفر است؛ پیامک‌های جدید در صف می‌مانند."
              : "اعتبار کمتر از ۱۰٬۰۰۰ تومان است؛ به‌زودی شارژ کنید."}
          </p>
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
          <ul className="sms-queue-list">
            {queue.map((row) => (
              <li key={row.id}>
                <div className="sms-queue-copy">
                  <strong>{smsMessageTitle(row.messageKey)}</strong>
                  <span className="muted small">
                    {row.caseNumber != null ? `CASE-${row.caseNumber}` : "بدون پرونده"}
                    {" · "}
                    <span dir="ltr">{row.mobileMasked}</span>
                    {" · "}
                    {faDateTime.format(new Date(row.createdAt))}
                  </span>
                </div>
                <button
                  type="button"
                  className="link"
                  disabled={busyCancel === row.id}
                  aria-busy={busyCancel === row.id}
                  onClick={() => void cancelOne(row.id)}
                >
                  {busyCancel === row.id ? "در حال حذف…" : "حذف از صف"}
                </button>
              </li>
            ))}
          </ul>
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
    </>
  );
}

/** Queue + cancelled sections for SmsCreditPage. */
export function SmsQueueSections({ canManageQueue }: { canManageQueue: boolean }) {
  const { notify } = useFeedback();
  const [queue, setQueue] = useState<SmsQueueRow[] | null>(null);
  const [cancelled, setCancelled] = useState<SmsCancelledRow[] | null>(null);
  const [busyCancel, setBusyCancel] = useState<string | null>(null);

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
          <p className="muted small">پیامکی منتظر شارژ نیست. بعد از اتمام اعتبار، پیامک‌ها اینجا می‌مانند تا شارژ شود.</p>
        ) : (
          <ul className="sms-queue-list">
            {queue.map((row) => (
              <li key={row.id}>
                <div className="sms-queue-copy">
                  <strong>{smsMessageTitle(row.messageKey)}</strong>
                  <span className="muted small">
                    {row.caseNumber != null ? `CASE-${row.caseNumber}` : "بدون پرونده"}
                    {" · "}
                    <span dir="ltr">{row.mobileMasked}</span>
                    {" · "}
                    {faDateTime.format(new Date(row.createdAt))}
                  </span>
                </div>
                <button
                  type="button"
                  className="link"
                  disabled={busyCancel === row.id}
                  aria-busy={busyCancel === row.id}
                  onClick={() => void cancelOne(row.id)}
                >
                  {busyCancel === row.id ? "در حال حذف…" : "حذف از صف"}
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>

      <h3>پاک‌شده‌ها (تا ۷ روز)</h3>
      <div className="card">
        {!cancelled ? (
          <Skeleton />
        ) : cancelled.length === 0 ? (
          <p className="muted small">پیامکی از صف پاک نشده است.</p>
        ) : (
          <ul className="sms-queue-list">
            {cancelled.map((row) => (
              <li key={row.id} className="cancelled">
                <div className="sms-queue-copy">
                  <strong>{smsMessageTitle(row.messageKey)}</strong>
                  <span className="muted small">
                    {row.caseNumber != null ? `CASE-${row.caseNumber}` : "بدون پرونده"}
                    {" · "}
                    <span dir="ltr">{row.mobileMasked}</span>
                  </span>
                  <span className="muted small">
                    پاک‌کننده: {row.cancelledByName ?? "—"}
                    {" · "}
                    {faDateTime.format(new Date(row.cancelledAt))}
                  </span>
                </div>
              </li>
            ))}
          </ul>
        )}
      </div>
    </>
  );
}
