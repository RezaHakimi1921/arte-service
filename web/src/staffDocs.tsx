import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { api, apiBlob, ApiError } from "./api";
import { Badge, SectionHead, Skeleton } from "./design";
import { useFeedback } from "./feedback";
import { ROLE_NAMES } from "./labels";
import { compress, COMPRESS_WORK } from "./photos";
import { SubPage } from "./settings";
import { SelectField, SelectSheet } from "./sheet";
import { Field, JalaliDateField, NumberInput, formatNumber } from "./ui";

/** Staff papers and سفته (doc 66 §6). The owner records; the apprentice's senior only looks. */

type Person = { membershipId: string; name: string; role: string };
type Doc = {
  id: string; kind: string; amountRials: number | null; serial: string | null; handedOn: string | null; handedTo: string | null;
  returnedOn: string | null; returnedTo: string | null; note: string | null; createdAt: string; deletedAt: string | null;
};
type DocEvent = { type: string; at: string; detail: string | null; by: string | null };

const KINDS = [
  { value: "safteh", label: "سفته" },
  { value: "national_card", label: "کارت ملی" },
  { value: "birth_certificate", label: "شناسنامه" },
  { value: "other_id", label: "مدرک دیگر" },
];
const kindName = (k: string) => KINDS.find((x) => x.value === k)?.label ?? k;
const EVENTS: Record<string, string> = { added: "ثبت شد", updated: "ویرایش شد", returned: "برگشت داده شد", deleted: "حذف شد", restored: "بازگردانی شد", viewed: "دیده شد" };
const day = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long", year: "numeric" });
const moment = new Intl.DateTimeFormat("fa-IR-u-ca-persian", { day: "numeric", month: "long", hour: "2-digit", minute: "2-digit" });
const message = (e: unknown) => (e instanceof ApiError ? e.message : "خطا در ارتباط با سرور");

export function StaffDocumentsPage({ onBack, canWrite }: { onBack: () => void; canWrite: boolean }) {
  const [people, setPeople] = useState<Person[] | null>(null);
  const [person, setPerson] = useState<Person | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { api<Person[]>("/api/v1/staff-documents/people").then(setPeople).catch((e) => setError(message(e))); }, []);

  if (person) return <SubPage title={`مدارک ${person.name}`} onBack={() => setPerson(null)} backLabel="مدارک کارآموزها"><PersonDocs person={person} canWrite={canWrite} /></SubPage>;
  return (
    <SubPage title="مدارک کارآموزها" onBack={onBack}>
      {error && <p className="error" role="alert">{error}</p>}
      {!people && !error && <Skeleton variant="rows" count={3} />}
      {people && people.length === 0 && (
        <p className="muted">{canWrite ? "هنوز همکاری ثبت نشده است. اول از «کارکنان و دسترسی‌ها» همکار اضافه کنید." : "کارآموزی به شما وصل نشده است."}</p>
      )}
      {people && people.length > 0 && (
        <div className="settings-list">
          {people.map((p) => (
            <button type="button" key={p.membershipId} className="settings-row" onClick={() => setPerson(p)}>
              <span className="settings-row-text"><span>{p.name}</span><span className="muted small">{ROLE_NAMES[p.role] ?? p.role}</span></span>
              <span className="chev" aria-hidden="true">‹</span>
            </button>
          ))}
        </div>
      )}
    </SubPage>
  );
}

export function PersonDocs({ person, canWrite }: { person: Pick<Person, "membershipId">; canWrite: boolean }) {
  const [docs, setDocs] = useState<Doc[] | null>(null);
  const [deleted, setDeleted] = useState<Doc[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const load = useCallback(async () => {
    try {
      setDocs(await api<Doc[]>(`/api/v1/staff-documents?membershipId=${person.membershipId}`));
      if (canWrite) setDeleted(await api<Doc[]>(`/api/v1/staff-documents?membershipId=${person.membershipId}&deleted=true`));
    } catch (e) {
      setError(message(e));
    }
  }, [person.membershipId, canWrite]);
  useEffect(() => { void load(); }, [load]);

  if (error) return <p className="error" role="alert">{error}</p>;
  if (!docs) return <Skeleton variant="cards" count={2} />;
  return (
    <>
      {docs.length === 0 && <p className="muted">مدرکی ثبت نشده است.</p>}
      {docs.map((d) => <DocCard key={d.id} doc={d} canWrite={canWrite} onChanged={load} />)}
      {canWrite && (adding
        ? <AddDoc membershipId={person.membershipId} onAdded={async () => { setAdding(false); await load(); }} onCancel={() => setAdding(false)} />
        : <button type="button" className="primary block" onClick={() => setAdding(true)}>+ افزودن مدرک</button>)}
      {canWrite && deleted.length > 0 && (
        <details className="extra">
          <summary>حذف‌شده‌ها ({formatNumber(deleted.length)})</summary>
          <div className="settings-list">
            {deleted.map((d) => (
              <div key={d.id} className="settings-row static">
                <span className="settings-row-text"><span>{kindName(d.kind)}</span><span className="muted small">{day.format(new Date(d.createdAt))}</span></span>
                <button type="button" className="link" onClick={() => void api(`/api/v1/staff-documents/${d.id}/restore`, { method: "POST" }).then(load).catch((e) => setError(message(e)))}>بازگردانی</button>
              </div>
            ))}
          </div>
        </details>
      )}
    </>
  );
}

function DocCard({ doc, canWrite, onChanged }: { doc: Doc; canWrite: boolean; onChanged: () => Promise<void> }) {
  const [image, setImage] = useState<string | null>(null);
  const [history, setHistory] = useState<DocEvent[] | null>(null);
  const [editing, setEditing] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const [busy, setBusy] = useState<"view" | "history" | "delete" | null>(null);
  const { notify } = useFeedback();
  useEffect(() => () => { if (image) URL.revokeObjectURL(image); }, [image]);

  async function run(kind: "view" | "history" | "delete", work: () => Promise<void>) {
    setBusy(kind);
    try { await work(); } catch (e) { notify(message(e), "error"); } finally { setBusy(null); }
  }

  return (
    <section className="intake-section doc-card">
      <SectionHead title={kindName(doc.kind)} action={doc.kind === "safteh"
        ? <Badge tone={doc.returnedOn ? "good" : "warn"}>{doc.returnedOn ? "برگشت داده شده" : "نزد کارگاه"}</Badge> : undefined} />
      {doc.amountRials != null && <p>مبلغ: <strong className="font-num">{formatNumber(Math.round(doc.amountRials / 10))} تومان</strong></p>}
      {doc.serial && <p>سریال: <span dir="ltr">{doc.serial}</span></p>}
      {(doc.handedOn || doc.handedTo) && <p>تحویل: {doc.handedOn ? day.format(new Date(doc.handedOn)) : "بدون تاریخ"}{doc.handedTo ? ` · به ${doc.handedTo}` : ""}</p>}
      {doc.returnedOn && <p>برگشت: {day.format(new Date(doc.returnedOn))}{doc.returnedTo ? ` · به ${doc.returnedTo}` : ""}</p>}
      {doc.note && <p className="muted">{doc.note}</p>}
      {image && <img className="doc-image" src={image} alt={kindName(doc.kind)} />}
      <div className="actions">
        <button type="button" disabled={busy === "view"} aria-busy={busy === "view"}
          onClick={() => image ? setImage(null) : void run("view", async () => setImage(URL.createObjectURL(await apiBlob(`/api/v1/staff-documents/${doc.id}/file`))))}>
          {image ? "بستن عکس" : "دیدن عکس"}
        </button>
        <button type="button" disabled={busy === "history"} aria-busy={busy === "history"}
          onClick={() => history ? setHistory(null) : void run("history", async () => setHistory(await api<DocEvent[]>(`/api/v1/staff-documents/${doc.id}/history`)))}>
          {history ? "بستن تاریخچه" : "تاریخچه"}
        </button>
        {canWrite && <button type="button" onClick={() => setEditing((x) => !x)}>ویرایش</button>}
        {canWrite && (
          <button type="button" className="danger-outline" disabled={busy === "delete"} aria-busy={busy === "delete"}
            onClick={() => confirm
              ? void run("delete", async () => { await api(`/api/v1/staff-documents/${doc.id}`, { method: "DELETE" }); await onChanged(); })
              : setConfirm(true)}>
            {confirm ? "حذف شود؟ دوباره بزنید" : "حذف"}
          </button>
        )}
      </div>
      {history && (
        <ul className="intake-summary">
          {history.map((h, i) => <li key={i}><span className="muted">{moment.format(new Date(h.at))}</span> {EVENTS[h.type] ?? h.type}{h.by ? ` · ${h.by}` : ""}</li>)}
        </ul>
      )}
      {editing && <EditDoc doc={doc} onDone={async (saved) => { setEditing(false); if (saved) { setHistory(null); await onChanged(); } }} />}
    </section>
  );
}

function EditDoc({ doc, onDone }: { doc: Doc; onDone: (saved: boolean) => void }) {
  const [amount, setAmount] = useState(doc.amountRials ? String(Math.round(doc.amountRials / 10)) : "");
  const [serial, setSerial] = useState(doc.serial ?? "");
  const [handedOn, setHandedOn] = useState(doc.handedOn ?? "");
  const [handedTo, setHandedTo] = useState(doc.handedTo ?? "");
  const [returnedOn, setReturnedOn] = useState(doc.returnedOn ?? "");
  const [returnedTo, setReturnedTo] = useState(doc.returnedTo ?? "");
  const [note, setNote] = useState(doc.note ?? "");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      await api(`/api/v1/staff-documents/${doc.id}`, {
        method: "PATCH",
        body: {
          amountRials: amount ? Number(amount) * 10 : undefined, serial, handedOn: handedOn || undefined, handedTo, note,
          returnedOn: returnedOn || undefined, returnedTo, clearReturn: !returnedOn && !!doc.returnedOn,
        },
      });
      onDone(true);
    } catch (err) {
      setError(message(err));
      setBusy(false);
    }
  }

  return (
    <form className="plain-form" onSubmit={save} noValidate>
      {doc.kind === "safteh" && <>
        <Field label="مبلغ سفته"><NumberInput value={amount} onChange={setAmount} max={11} suffix="تومان" /></Field>
        <Field label="سریال سفته"><input dir="ltr" value={serial} maxLength={40} onChange={(e) => setSerial(e.target.value)} /></Field>
      </>}
      <Field label="تاریخ تحویل"><JalaliDateField value={handedOn} onChange={setHandedOn} allowEmpty emptyLabel="ثبت نشده" /></Field>
      <Field label="به چه کسی تحویل شد"><input value={handedTo} maxLength={80} onChange={(e) => setHandedTo(e.target.value)} /></Field>
      <Field label="تاریخ برگشت"><JalaliDateField value={returnedOn} onChange={setReturnedOn} allowEmpty emptyLabel="برگشت داده نشده" /></Field>
      <Field label="به چه کسی برگشت داده شد"><input value={returnedTo} maxLength={80} onChange={(e) => setReturnedTo(e.target.value)} /></Field>
      <Field label="توضیح"><textarea rows={2} value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} /></Field>
      {error && <span className="error" role="alert">{error}</span>}
      <button type="submit" className="primary block" disabled={busy} aria-busy={busy}>{busy ? "در حال ذخیره…" : "ذخیره‌ی تغییرات"}</button>
      <button type="button" onClick={() => onDone(false)}>انصراف</button>
    </form>
  );
}

function AddDoc({ membershipId, onAdded, onCancel }: { membershipId: string; onAdded: () => Promise<void>; onCancel: () => void }) {
  const [kind, setKind] = useState("safteh");
  const [pick, setPick] = useState(false);
  const [photo, setPhoto] = useState<{ blob: Blob; url: string } | null>(null);
  const [amount, setAmount] = useState("");
  const [serial, setSerial] = useState("");
  const [handedOn, setHandedOn] = useState("");
  const [handedTo, setHandedTo] = useState("");
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<"photo" | "save" | null>(null);
  const camera = useRef<HTMLInputElement>(null);
  const gallery = useRef<HTMLInputElement>(null);
  const { notify } = useFeedback();
  useEffect(() => () => { if (photo) URL.revokeObjectURL(photo.url); }, [photo]);

  async function choose(file: File | undefined) {
    if (!file) return;
    setBusy("photo");
    try {
      const blob = await compress(file, COMPRESS_WORK);
      setPhoto({ blob, url: URL.createObjectURL(blob) });
      setError(null);
    } catch {
      setError("این فایل عکس نیست.");
    } finally {
      setBusy(null);
    }
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!photo) { setError("عکس مدرک را اضافه کنید."); return; }
    if (kind === "safteh" && !amount) { setError("مبلغ سفته را وارد کنید."); return; }
    setBusy("save");
    const form = new FormData();
    form.append("membershipId", membershipId);
    form.append("kind", kind);
    form.append("file", photo.blob, "doc.jpg");
    if (kind === "safteh") {
      form.append("amountRials", String(Number(amount) * 10));
      form.append("serial", serial);
    }
    if (handedOn) form.append("handedOn", handedOn.slice(0, 10));
    form.append("handedTo", handedTo);
    form.append("note", note);
    try {
      await api("/api/v1/staff-documents", { body: form });
      setPhoto(null); setAmount(""); setSerial(""); setHandedOn(""); setHandedTo(""); setNote(""); setError(null);
      notify("مدرک ثبت شد");
      await onAdded();
    } catch (err) {
      setError(message(err));
    } finally {
      setBusy(null);
    }
  }

  return (
    <form className="intake-section" onSubmit={save} noValidate>
      <SectionHead title="افزودن مدرک" />
      <div className="field">
        <span className="label">نوع مدرک</span>
        <SelectField label={kindName(kind)} placeholder="انتخاب" onOpen={() => setPick(true)} />
        <SelectSheet open={pick} title="نوع مدرک" value={kind} items={KINDS} onClose={() => setPick(false)}
          onSelect={(v) => { setKind(v ?? "safteh"); setPick(false); }} />
      </div>
      <input ref={camera} type="file" accept="image/*" capture="environment" hidden onChange={(e) => { void choose(e.target.files?.[0]); e.target.value = ""; }} />
      <input ref={gallery} type="file" accept="image/*" hidden onChange={(e) => { void choose(e.target.files?.[0]); e.target.value = ""; }} />
      {photo && <img className="doc-image" src={photo.url} alt="عکس انتخاب‌شده" />}
      <div className="grid-2">
        <button type="button" className="secondary" disabled={busy !== null} onClick={() => camera.current?.click()}>گرفتن عکس</button>
        <button type="button" className="secondary" disabled={busy !== null} onClick={() => gallery.current?.click()}>انتخاب از گالری</button>
      </div>
      {kind === "safteh" && <>
        <Field label="مبلغ سفته"><NumberInput value={amount} onChange={setAmount} max={11} suffix="تومان" /></Field>
        <Field label="سریال سفته (اختیاری)"><input dir="ltr" value={serial} maxLength={40} onChange={(e) => setSerial(e.target.value)} /></Field>
      </>}
      <Field label="تاریخ تحویل (اختیاری)"><JalaliDateField value={handedOn} onChange={setHandedOn} allowEmpty emptyLabel="ثبت نشده" /></Field>
      <Field label="به چه کسی تحویل شد (اختیاری)"><input value={handedTo} maxLength={80} onChange={(e) => setHandedTo(e.target.value)} /></Field>
      <Field label="توضیح (اختیاری)"><textarea rows={2} value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} /></Field>
      {error && <span className="error" role="alert">{error}</span>}
      <button type="submit" className="primary block" disabled={busy !== null} aria-busy={busy !== null}>
        {busy === "save" ? "در حال ثبت مدرک…" : busy === "photo" ? "در حال آماده‌سازی عکس…" : "ثبت مدرک"}
      </button>
      <button type="button" disabled={busy !== null} onClick={onCancel}>انصراف</button>
    </form>
  );
}
