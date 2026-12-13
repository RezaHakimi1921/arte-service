import { useCallback, useEffect, useState } from "react";
import { ApiError, api } from "./api";
import { Skeleton } from "./design";
import { useFeedback } from "./feedback";
import { jalaliDate } from "./license";
import { SubPage } from "./settings";
import { BottomSheet, SelectField, SelectSheet, type SelectItem } from "./sheet";
import { Field, JalaliDateField, formatNumber, toMobileDigits } from "./ui";

const errorText = (e: unknown) => (e instanceof ApiError ? e.message : "خطا در ارتباط با سرور");

export type BranchSendLogRow = {
  id: string;
  caseId: string | null;
  caseNumber: number | null;
  messageKey: string;
  messageTitle: string;
  mobile: string;
  status: string;
  statusTitle: string;
  error: string | null;
  errorText: string | null;
  parts: number;
  bodyText: string | null;
  createdAt: string;
};

type SendLogPage = { skip: number; take: number; hasMore: boolean; items: BranchSendLogRow[] };

const STATUS_ITEMS: SelectItem[] = [
  { value: "sent", label: "ارسال‌شده" },
  { value: "queued", label: "در صف" },
  { value: "skipped", label: "رد شده" },
  { value: "failed", label: "ناموفق" },
];

/** Shop messages only — OTP is never listed for the branch. */
const MESSAGE_ITEMS: SelectItem[] = [
  { value: "case.opened", label: "هنگام پذیرش" },
  { value: "case.ready", label: "آماده‌ی تحویل" },
  { value: "case.delivered", label: "هنگام تحویل" },
  { value: "case.link", label: "لینک پیگیری" },
  { value: "case.waiting_part", label: "منتظر قطعه" },
  { value: "survey.request", label: "نظرسنجی" },
  { value: "staff.work_finished", label: "پیام به استادکار" },
];

const PAGE_SIZE = 40;
const faDateTime = new Intl.DateTimeFormat("fa-IR-u-ca-persian", {
  day: "numeric", month: "short", hour: "2-digit", minute: "2-digit",
});

function dayStartIso(isoDate: string) {
  return new Date(`${isoDate}T00:00:00`).toISOString();
}
function dayEndIso(isoDate: string) {
  return new Date(`${isoDate}T23:59:59.999`).toISOString();
}

function statusClass(status: string) {
  if (status === "sent") return "ok";
  if (status === "queued") return "pending";
  return "bad";
}

/** Settings → گزارش پیام‌های ارسالی (doc 47 phase 6). */
export function BranchSmsSendLogPage({
  onBack,
  onOpenCase,
}: {
  onBack: () => void;
  onOpenCase?: (caseId: string) => void;
}) {
  const { notify } = useFeedback();
  const [status, setStatus] = useState<string | null>(null);
  const [messageKey, setMessageKey] = useState<string | null>(null);
  const [fromDay, setFromDay] = useState("");
  const [toDay, setToDay] = useState("");
  const [mobile, setMobile] = useState("");
  const [mobileQ, setMobileQ] = useState("");
  const [picker, setPicker] = useState<null | "status" | "message">(null);
  const [rows, setRows] = useState<BranchSendLogRow[] | null>(null);
  const [hasMore, setHasMore] = useState(false);
  const [skip, setSkip] = useState(0);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [detail, setDetail] = useState<BranchSendLogRow | null>(null);

  useEffect(() => {
    const t = window.setTimeout(() => setMobileQ(mobile), 250);
    return () => window.clearTimeout(t);
  }, [mobile]);

  const loadPage = useCallback(async (pageSkip: number, append: boolean) => {
    if (append) setLoadingMore(true);
    else setLoading(true);
    try {
      const p = new URLSearchParams();
      p.set("take", String(PAGE_SIZE));
      p.set("skip", String(pageSkip));
      if (status) p.set("status", status);
      if (messageKey) p.set("messageKey", messageKey);
      if (fromDay) p.set("from", dayStartIso(fromDay));
      if (toDay) p.set("to", dayEndIso(toDay));
      if (mobileQ) p.set("mobile", mobileQ);
      const page = await api<SendLogPage>(`/api/v1/sms/send-logs?${p}`);
      setHasMore(page.hasMore);
      setRows((prev) => (append && prev ? [...prev, ...page.items] : page.items));
      setSkip(pageSkip);
    } catch (e) {
      notify(errorText(e), "error");
      if (!append) setRows([]);
    } finally {
      setLoading(false);
      setLoadingMore(false);
    }
  }, [status, messageKey, fromDay, toDay, mobileQ, notify]);

  useEffect(() => { void loadPage(0, false); }, [loadPage]);

  const statusLabel = STATUS_ITEMS.find((s) => s.value === status)?.label;
  const messageLabel = MESSAGE_ITEMS.find((s) => s.value === messageKey)?.label;

  return (
    <SubPage title="گزارش پیام‌های ارسالی" onBack={onBack}>
      <p className="muted small">پیامک‌های همین شعبه به مشتریان و کارکنان. برای دیدن متن کامل، روی هر ردیف بزنید.</p>

      <div className="card stack" style={{ gap: "var(--sp-3)", marginBottom: "var(--sp-3)" }}>
        <Field label="وضعیت">
          <SelectField label={statusLabel} placeholder="همه" onOpen={() => setPicker("status")} />
        </Field>
        <Field label="نوع پیام">
          <SelectField label={messageLabel} placeholder="همه" onOpen={() => setPicker("message")} />
        </Field>
        <Field label="از تاریخ">
          <JalaliDateField value={fromDay} onChange={setFromDay} allowEmpty emptyLabel="بدون شروع" />
        </Field>
        <Field label="تا تاریخ">
          <JalaliDateField value={toDay} onChange={setToDay} allowEmpty emptyLabel="بدون پایان" />
        </Field>
        <Field label="شماره موبایل">
          <input
            type="tel" inputMode="numeric" dir="ltr" className="font-num"
            placeholder="09xxxxxxxxx" maxLength={11} aria-label="جستجوی شماره"
            value={mobile} onChange={(e) => setMobile(toMobileDigits(e.target.value))}
          />
        </Field>
      </div>

      {loading && !rows ? (
        <Skeleton />
      ) : rows && rows.length === 0 ? (
        <div className="card">
          <h3>هنوز پیامکی نیست</h3>
          <p className="muted small">با پذیرش پرونده یا ارسال لینک پیگیری، ردیف‌ها اینجا می‌آیند.</p>
        </div>
      ) : (
        <ul className="sms-log sms-send-log-list">
          {rows?.map((row) => (
            <li key={row.id} className={statusClass(row.status)}>
              <button type="button" className="sms-send-log-row" onClick={() => setDetail(row)}>
                <span className="sms-log-copy">
                  <strong>{row.messageTitle}</strong>
                  <span className="muted small">
                    <span className="font-num" dir="ltr">{row.mobile}</span>
                    {row.caseNumber != null ? ` · CASE-${row.caseNumber}` : ""}
                    {" · "}
                    {faDateTime.format(new Date(row.createdAt))}
                  </span>
                  {row.bodyText && (
                    <span className="muted small sms-send-log-preview">{row.bodyText}</span>
                  )}
                </span>
                <span className="sms-log-state">{row.statusTitle}</span>
              </button>
            </li>
          ))}
        </ul>
      )}

      {hasMore && (
        <button
          type="button"
          className="secondary block"
          disabled={loadingMore}
          aria-busy={loadingMore}
          onClick={() => void loadPage(skip + PAGE_SIZE, true)}
        >
          {loadingMore ? "در حال بارگذاری…" : "موارد بیشتر"}
        </button>
      )}

      <SelectSheet open={picker === "status"} title="وضعیت" value={status} noneLabel="همه"
        items={STATUS_ITEMS} onClose={() => setPicker(null)}
        onSelect={(v) => { setStatus(v); setPicker(null); }} />
      <SelectSheet open={picker === "message"} title="نوع پیام" value={messageKey} noneLabel="همه"
        items={MESSAGE_ITEMS} onClose={() => setPicker(null)}
        onSelect={(v) => { setMessageKey(v); setPicker(null); }} />

      <BottomSheet
        open={!!detail}
        title={detail?.messageTitle ?? "متن پیامک"}
        onClose={() => setDetail(null)}
        footer={detail?.caseId && onOpenCase ? (
          <button
            type="button"
            className="secondary block"
            onClick={() => {
              const id = detail.caseId!;
              setDetail(null);
              onOpenCase(id);
            }}
          >
            {detail.caseNumber != null ? `باز کردن CASE-${detail.caseNumber}` : "باز کردن پرونده"}
          </button>
        ) : undefined}
      >
        {detail && (
          <div className="stack" style={{ gap: "var(--sp-3)" }}>
            <p className="muted small">
              <span className="font-num" dir="ltr">{detail.mobile}</span>
              {" · "}
              {detail.statusTitle}
              {detail.parts > 0 && <> · <span className="font-num">{formatNumber(detail.parts)}</span> پارت</>}
              {" · "}
              {jalaliDate.format(new Date(detail.createdAt))}
            </p>
            {detail.errorText && <p className="error" role="status">{detail.errorText}</p>}
            <div className="card sms-send-log-body">
              <pre>{detail.bodyText?.trim() || "متن این پیامک ذخیره نشده است."}</pre>
            </div>
          </div>
        )}
      </BottomSheet>
    </SubPage>
  );
}
