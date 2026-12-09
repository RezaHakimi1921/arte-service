import { useCallback, useEffect, useState } from "react";
import { ApiError, api } from "./api";
import { Skeleton } from "./design";
import { useFeedback } from "./feedback";
import { jalaliDate } from "./license";
import { BottomSheet, SelectField, SelectSheet, type SelectItem } from "./sheet";
import { Field, JalaliDateField, formatNumber, toMobileDigits } from "./ui";

const errorText = (e: unknown) => (e instanceof ApiError ? e.message : "خطا در ارتباط با سرور");

type SendLogRow = {
  id: string;
  tenantId: string | null;
  tenantName: string | null;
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
  provider: string | null;
  providerMessageId: string | null;
  bodyText: string | null;
  createdAt: string;
};

type SendLogPage = { skip: number; take: number; hasMore: boolean; items: SendLogRow[] };
type BranchOpt = { id: string; name: string };

const STATUS_ITEMS: SelectItem[] = [
  { value: "sent", label: "ارسال‌شده" },
  { value: "queued", label: "در صف" },
  { value: "skipped", label: "رد شده (بدون ارسال)" },
  { value: "failed", label: "ناموفق" },
];

const MESSAGE_ITEMS: SelectItem[] = [
  { value: "auth.otp", label: "کد ورود" },
  { value: "case.opened", label: "هنگام پذیرش" },
  { value: "case.ready", label: "آماده‌ی تحویل" },
  { value: "case.delivered", label: "هنگام تحویل" },
  { value: "case.link", label: "ارسال دوباره‌ی لینک" },
  { value: "case.waiting_part", label: "منتظر قطعه‌ی مشتری" },
  { value: "survey.request", label: "نظرسنجی بعد از تحویل" },
  { value: "staff.work_finished", label: "پیام به استادکار" },
];

const PAGE_SIZE = 50;

function dayStartIso(isoDate: string) {
  return new Date(`${isoDate}T00:00:00`).toISOString();
}
function dayEndIso(isoDate: string) {
  return new Date(`${isoDate}T23:59:59.999`).toISOString();
}

async function openCaseInShop(tenantId: string, caseId: string) {
  await api(`/api/v1/admin/businesses/${tenantId}/support`, { method: "POST" });
  const main = location.hostname.startsWith("adminservice.")
    ? location.origin.replace("//adminservice.", "//service.")
    : location.origin;
  location.href = `${main}/?branch=${tenantId}&case=${caseId}`;
}

/** Platform-admin list of every SMS attempt (doc 47 phase 2). */
export function AdminSmsSendLogPage({ onBack }: { onBack: () => void }) {
  const { notify } = useFeedback();
  const [branches, setBranches] = useState<BranchOpt[] | null>(null);
  const [tenantId, setTenantId] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [messageKey, setMessageKey] = useState<string | null>(null);
  const [fromDay, setFromDay] = useState("");
  const [toDay, setToDay] = useState("");
  const [mobile, setMobile] = useState("");
  const [mobileQ, setMobileQ] = useState("");
  const [picker, setPicker] = useState<null | "tenant" | "status" | "message">(null);
  const [rows, setRows] = useState<SendLogRow[] | null>(null);
  const [hasMore, setHasMore] = useState(false);
  const [skip, setSkip] = useState(0);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [detail, setDetail] = useState<SendLogRow | null>(null);
  const [openingCase, setOpeningCase] = useState(false);

  useEffect(() => {
    api<{ id: string; name: string }[]>("/api/v1/admin/businesses")
      .then((list) => setBranches(list.map((b) => ({ id: b.id, name: b.name }))))
      .catch((e) => { notify(errorText(e), "error"); setBranches([]); });
  }, [notify]);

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
      if (tenantId) p.set("tenantId", tenantId);
      if (status) p.set("status", status);
      if (messageKey) p.set("messageKey", messageKey);
      if (fromDay) p.set("from", dayStartIso(fromDay));
      if (toDay) p.set("to", dayEndIso(toDay));
      if (mobileQ) p.set("mobile", mobileQ);
      const page = await api<SendLogPage>(`/api/v1/admin/sms/send-logs?${p}`);
      setHasMore(page.hasMore);
      setRows((prev) => append && prev ? [...prev, ...page.items] : page.items);
      setSkip(pageSkip);
    } catch (e) {
      notify(errorText(e), "error");
      if (!append) setRows([]);
    } finally {
      setLoading(false);
      setLoadingMore(false);
    }
  }, [tenantId, status, messageKey, fromDay, toDay, mobileQ, notify]);

  useEffect(() => { void loadPage(0, false); }, [loadPage]);

  const tenantLabel = tenantId ? branches?.find((b) => b.id === tenantId)?.name : undefined;
  const statusLabel = STATUS_ITEMS.find((s) => s.value === status)?.label;
  const messageLabel = MESSAGE_ITEMS.find((s) => s.value === messageKey)?.label;
  const branchItems: SelectItem[] = (branches ?? []).map((b) => ({ value: b.id, label: b.name }));

  return (
    <section className="admin">
      <button type="button" className="link back" onClick={onBack}>→ پیامک و شارژ</button>
      <h2>لاگ پیامک</h2>
      <p className="muted small">همه‌ی تلاش‌های ارسال (شعبه و کد ورود). متن کامل فقط برای ادمین آرته است.</p>

      <div className="card admin-facts" style={{ display: "grid", gap: "var(--sp-3)" }}>
        <Field label="شعبه">
          <SelectField label={tenantLabel} placeholder="همه شعبه‌ها" onOpen={() => setPicker("tenant")} />
        </Field>
        <Field label="وضعیت">
          <SelectField label={statusLabel} placeholder="همه وضعیت‌ها" onOpen={() => setPicker("status")} />
        </Field>
        <Field label="نوع پیام">
          <SelectField label={messageLabel} placeholder="همه نوع‌ها" onOpen={() => setPicker("message")} />
        </Field>
        <Field label="از تاریخ">
          <JalaliDateField value={fromDay} onChange={setFromDay} allowEmpty emptyLabel="بدون شروع" />
        </Field>
        <Field label="تا تاریخ">
          <JalaliDateField value={toDay} onChange={setToDay} allowEmpty emptyLabel="بدون پایان" />
        </Field>
        <Field label="جستجوی شماره">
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
        <div className="card admin-facts">
          <h3>هنوز لاگی با این فیلتر نیست</h3>
          <p className="muted">با پذیرش پرونده، ارسال لینک یا درخواست کد ورود، ردیف‌ها اینجا می‌آیند. فیلترها را کم کنید یا بازه را عوض کنید.</p>
        </div>
      ) : (
        <div className="settings-list">
          {rows?.map((row) => (
            <button key={row.id} type="button" className="settings-row admin-row" onClick={() => setDetail(row)}>
              <span className="settings-row-text">
                <strong>{row.messageTitle}</strong>
                <span className="muted small">
                  {row.tenantName ?? "آرته (کد ورود)"} · <span className="font-num">{row.mobile}</span> · {row.statusTitle}
                  {row.caseNumber != null ? ` · CASE-${row.caseNumber}` : ""}
                </span>
                <span className="muted small">{jalaliDate.format(new Date(row.createdAt))}</span>
              </span>
              <span className="font-num muted small">{formatNumber(row.parts)} پارت</span>
              <span className="muted" aria-hidden="true">‹</span>
            </button>
          ))}
        </div>
      )}

      {hasMore && (
        <button type="button" className="block" disabled={loadingMore} aria-busy={loadingMore}
          onClick={() => void loadPage(skip + PAGE_SIZE, true)}>
          {loadingMore ? "در حال بارگذاری…" : "موارد بیشتر"}
        </button>
      )}

      <SelectSheet open={picker === "tenant"} title="شعبه" value={tenantId} noneLabel="همه شعبه‌ها"
        items={branchItems} onClose={() => setPicker(null)}
        onSelect={(v) => { setTenantId(v); setPicker(null); }} />
      <SelectSheet open={picker === "status"} title="وضعیت" value={status} noneLabel="همه وضعیت‌ها"
        items={STATUS_ITEMS} onClose={() => setPicker(null)}
        onSelect={(v) => { setStatus(v); setPicker(null); }} />
      <SelectSheet open={picker === "message"} title="نوع پیام" value={messageKey} noneLabel="همه نوع‌ها"
        items={MESSAGE_ITEMS} onClose={() => setPicker(null)}
        onSelect={(v) => { setMessageKey(v); setPicker(null); }} />

      <BottomSheet open={!!detail} title="جزئیات پیامک" onClose={() => setDetail(null)}
        footer={detail?.tenantId && detail.caseId ? (
          <button type="button" className="primary block" disabled={openingCase} aria-busy={openingCase}
            onClick={async () => {
              setOpeningCase(true);
              try { await openCaseInShop(detail.tenantId!, detail.caseId!); }
              catch (e) { notify(errorText(e), "error"); setOpeningCase(false); }
            }}>
            {openingCase ? "در حال باز کردن پرونده…" : detail.caseNumber != null ? `باز کردن CASE-${detail.caseNumber}` : "باز کردن پرونده"}
          </button>
        ) : undefined}>
        {detail && (
          <div className="admin-facts" style={{ display: "grid", gap: "var(--sp-2)" }}>
            <p><span className="muted">نوع:</span> {detail.messageTitle}</p>
            <p><span className="muted">وضعیت:</span> {detail.statusTitle}</p>
            <p><span className="muted">شعبه:</span> {detail.tenantName ?? "— (هزینه آرته)"}</p>
            <p><span className="muted">شماره:</span> <span className="font-num">{detail.mobile}</span></p>
            <p><span className="muted">پارت:</span> <span className="font-num">{formatNumber(detail.parts)}</span></p>
            <p><span className="muted">ارائه‌دهنده:</span> {detail.provider ?? "—"}</p>
            {detail.providerMessageId && <p className="muted small">شناسه: {detail.providerMessageId}</p>}
            {detail.errorText && <p className="error" role="status">{detail.errorText}</p>}
            <p className="muted small">{jalaliDate.format(new Date(detail.createdAt))}</p>
            <div className="card">
              <h3>متن پیام</h3>
              <pre style={{ whiteSpace: "pre-wrap", margin: 0, fontFamily: "inherit" }}>{detail.bodyText || "—"}</pre>
            </div>
          </div>
        )}
      </BottomSheet>
    </section>
  );
}
