import { useEffect, useRef, useState } from "react";
import { ApiError, api, apiBlob } from "./api";
import { useFeedback } from "./feedback";
import { BottomSheet, SheetOption } from "./sheet";
import { formatNumber } from "./ui";
import { MediaLockNote } from "./license";

export type CasePhoto = {
  id: string; stageKey: string; caption: string | null; createdAt: string; visibleToCustomer: boolean;
  isVideo?: boolean; processingStatus?: string | null;
};

export const MAX_VIDEO_BYTES = 200 * 1024 * 1024;
export const MAX_VIDEO_SECONDS = 90;

/** Case / damage / intake work photos (doc 63). */
export const COMPRESS_WORK = { maxSide: 1280, quality: 0.72 } as const;
/** Receipts: customer, case payment, license, SMS top-up (doc 63). */
export const COMPRESS_RECEIPT = { maxSide: 1600, quality: 0.80 } as const;

export type CompressOpts = { maxSide: number; quality: number };

/** True when this browser can decode the clip (phone clips in H.265 often cannot be played by other browsers). */
function playable(file: File): Promise<boolean> {
  return new Promise((resolve) => {
    const v = document.createElement("video");
    const url = URL.createObjectURL(file);
    const done = (ok: boolean) => { URL.revokeObjectURL(url); resolve(ok); };
    v.preload = "metadata"; v.muted = true;
    v.onloadedmetadata = () => done(v.videoWidth > 0);
    v.onerror = () => done(false);
    setTimeout(() => done(false), 6000);
    v.src = url;
  });
}

/** Duration in seconds from metadata, or null if the browser cannot read it (upload still allowed). */
export function videoDurationSeconds(file: File): Promise<number | null> {
  return new Promise((resolve) => {
    const v = document.createElement("video");
    const url = URL.createObjectURL(file);
    const done = (sec: number | null) => { URL.revokeObjectURL(url); resolve(sec); };
    v.preload = "metadata"; v.muted = true;
    v.onloadedmetadata = () => {
      const d = v.duration;
      done(Number.isFinite(d) && d > 0 ? d : null);
    };
    v.onerror = () => done(null);
    setTimeout(() => done(null), 6000);
    v.src = url;
  });
}

/** Persian error if the clip is too big or longer than 90s; null when OK (or duration unknown). */
export async function videoRejectReason(file: File): Promise<string | null> {
  if (file.size > MAX_VIDEO_BYTES)
    return "فیلم بزرگ‌تر از ۲۰۰ مگابایت است. کیفیت دوربین را روی ۱۰۸۰p بگذارید.";
  const sec = await videoDurationSeconds(file);
  if (sec != null && sec > MAX_VIDEO_SECONDS)
    return "این فیلم بیشتر از ۹۰ ثانیه است. کوتاه‌تر بگیرید.";
  return null;
}

const STAGE_HINT: Record<string, string> = {
  received: "پذیرش", diagnosing: "عیب‌یابی", awaiting_approval: "تأیید", awaiting_parts: "انتظار قطعه",
  repairing: "حین تعمیر", review: "بازبینی", ready: "آماده تحویل", delivered: "تحویل",
};

/** Shrink and re-encode as JPEG (no WebP); strips camera metadata. Caller must pass work or receipt opts. */
export async function compress(file: File, opts: CompressOpts): Promise<Blob> {
  const bitmap = await createImageBitmap(file).catch(() => null);
  if (!bitmap) return file;
  const scale = Math.min(1, opts.maxSide / Math.max(bitmap.width, bitmap.height));
  const canvas = document.createElement("canvas");
  canvas.width = Math.round(bitmap.width * scale);
  canvas.height = Math.round(bitmap.height * scale);
  canvas.getContext("2d")!.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
  bitmap.close();
  return new Promise((resolve) => canvas.toBlob((b) => resolve(b ?? file), "image/jpeg", opts.quality));
}

/** Shown under camera/gallery actions wherever video can be picked (doc 63). */
export function VideoLimitHint() {
  return <p className="hint muted small">فیلم تا ۹۰ ثانیه باشد.</p>;
}

/** Loads a protected photo with the bearer token and shows it from a blob URL. */
function Thumb({ photo, onOpen }: { photo: CasePhoto; onOpen: (url: string) => void }) {
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const preparing = photo.isVideo && photo.processingStatus === "processing";
  const prepFailed = photo.isVideo && photo.processingStatus === "failed";
  useEffect(() => {
    let alive = true;
    let made: string | null = null;
    if (preparing || prepFailed) { setUrl(null); setFailed(!!prepFailed); return; }
    apiBlob(`/api/v1/attachments/${photo.id}`)
      .then((b) => { made = URL.createObjectURL(b); if (alive) setUrl(made); else URL.revokeObjectURL(made); })
      .catch(() => alive && setFailed(true));
    return () => { alive = false; if (made) URL.revokeObjectURL(made); };
  }, [photo.id, preparing, prepFailed]);
  return (
    <button type="button" className="photo-thumb" onClick={() => url && onOpen(url)}
      aria-label={`${photo.isVideo ? "فیلم" : "عکس"} ${STAGE_HINT[photo.stageKey] ?? ""}`}
      aria-busy={preparing || (!url && !failed && !prepFailed)} disabled={preparing || prepFailed}>
      {preparing ? <span className="muted small">در حال آماده‌سازی</span>
        : prepFailed ? <span className="muted small">آماده‌سازی ناموفق</span>
        : url ? (photo.isVideo ? <video src={url} muted playsInline preload="metadata" /> : <img src={url} alt="" />)
          : <span className="muted small">{failed ? "!" : ""}</span>}
      {photo.visibleToCustomer && <span className="photo-shared" title="مشتری این عکس را می‌بیند">مشتری</span>}
      <span className="photo-tag small">{STAGE_HINT[photo.stageKey] ?? ""}</span>
    </button>
  );
}

/**
 * Photo evidence on a case without extra workflow steps: anyone working on the case can add a photo at any
 * stage; pick camera or gallery (capture alone blocks the gallery on many phones).
 */
export function PhotoSection({ caseId, photos, stageKey, canAdd, onChange, visibleByDefault, bare = false, mediaLocked = false, onBuyAddon }: {
  caseId: string; photos: CasePhoto[]; stageKey: string; canAdd: boolean; onChange: () => void; visibleByDefault: boolean; bare?: boolean;
  mediaLocked?: boolean; onBuyAddon?: () => void;
}) {
  // Whether the next photos are shown on the customer's tracking page; starts from the business setting.
  const [share, setShare] = useState(visibleByDefault);
  const { notify } = useFeedback();
  const cameraInput = useRef<HTMLInputElement>(null);
  const galleryInput = useRef<HTMLInputElement>(null);
  const [uploading, setUploading] = useState(false);
  const [viewing, setViewing] = useState<{ photo: CasePhoto; url: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const [videoFailed, setVideoFailed] = useState(false);
  const [lockText, setLockText] = useState<string | null>(null);
  useEffect(() => setVideoFailed(false), [viewing]);

  async function upload(files: FileList | null) {
    if (!files || files.length === 0) return;
    setUploading(true);
    try {
      for (const file of Array.from(files).slice(0, 6)) {
        const form = new FormData();
        if (file.type.startsWith("video/")) {
          const reject = await videoRejectReason(file);
          if (reject) { notify(reject, "error"); continue; }
          if (!(await playable(file))) notify("این فیلم در همه‌ی مرورگرها پخش نمی‌شود (احتمالاً فرمت H.265). در تنظیمات دوربین حالت «سازگارترین» را انتخاب کنید.", "error");
          form.append("file", file, file.name || "video.mp4");
        } else form.append("file", await compress(file, COMPRESS_WORK), "photo.jpg");
        form.append("visibleToCustomer", share ? "true" : "false");
        await api(`/api/v1/cases/${caseId}/attachments`, { body: form });
      }
      notify(files.length > 1 ? `${formatNumber(files.length)} فایل اضافه شد` : "اضافه شد");
      onChange();
    } catch (err) {
      const code = err instanceof ApiError ? String(err.body?.code ?? "") : "";
      if (code === "feature_not_in_plan" || code === "media_quota_exhausted")
        setLockText(err instanceof ApiError ? err.message : "این امکان در پلن فعلی نیست.");
      else notify(err instanceof ApiError ? err.message : "بارگذاری عکس انجام نشد", "error");
    } finally {
      setUploading(false);
      for (const ref of [cameraInput, galleryInput]) {
        if (ref.current) ref.current.value = "";
      }
    }
  }

  async function toggleShare(photo: CasePhoto, visible: boolean) {
    setBusy(true);
    try {
      await api(`/api/v1/attachments/${photo.id}`, { method: "PATCH", body: { visibleToCustomer: visible } });
      setViewing((v) => (v ? { ...v, photo: { ...v.photo, visibleToCustomer: visible } } : v));
      notify(visible ? "مشتری این عکس را می‌بیند" : "عکس از صفحه‌ی مشتری برداشته شد");
      onChange();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "خطا", "error");
    } finally {
      setBusy(false);
    }
  }

  async function remove(photo: CasePhoto) {
    setBusy(true);
    try {
      await api(`/api/v1/attachments/${photo.id}`, { method: "DELETE" });
      setViewing(null);
      notify("عکس حذف شد");
      onChange();
    } catch (err) {
      notify(err instanceof ApiError ? err.message : "خطا", "error");
    } finally {
      setBusy(false);
    }
  }

  const hint = stageKey === "repairing" ? "قبل از فرستادن برای بازبینی، از کار انجام‌شده عکس بگیرید."
    : stageKey === "ready" ? "هنگام تحویل از وضعیت وسیله عکس بگیرید." : null;
  const photoCount = photos.filter((p) => !p.isVideo).length;
  const videoCount = photos.filter((p) => !!p.isVideo).length;
  const locked = mediaLocked || lockText;
  const addButtons = canAdd && !locked && (
    <>
      <div className={`photo-add-row${bare ? " stacked" : ""}`}>
        <button type="button" className={bare ? "secondary block case-step-cta" : undefined}
          onClick={() => cameraInput.current?.click()} disabled={uploading} aria-busy={uploading}>
          {uploading ? "در حال بارگذاری…" : "گرفتن عکس / فیلم"}
        </button>
        <button type="button" className={bare ? "secondary block case-step-cta" : undefined}
          onClick={() => galleryInput.current?.click()} disabled={uploading} aria-busy={uploading}>
          {uploading ? "در حال بارگذاری…" : "انتخاب از گالری"}
        </button>
      </div>
      <VideoLimitHint />
    </>
  );

  const body = (
    <>
      {!bare && (
        <div className="photos-head">
          <h3>
            عکس و فیلم
            {photos.length > 0 && (
              <span className="muted small font-num">
                {" "}({[
                  photoCount > 0 ? `${formatNumber(photoCount)} عکس` : null,
                  videoCount > 0 ? `${formatNumber(videoCount)} فیلم` : null,
                ].filter(Boolean).join(" · ")})
              </span>
            )}
          </h3>
          {addButtons}
        </div>
      )}
      {bare && addButtons}
      {canAdd && locked && (
        <MediaLockNote
          text={lockText ?? "عکس و فیلم در پلن فعلی نیست. پرونده‌های قبلی همین‌جا می‌مانند."}
          onBuy={onBuyAddon}
        />
      )}
      <input ref={cameraInput} type="file" accept="image/*,video/*" capture="environment" multiple hidden onChange={(e) => { void upload(e.target.files); }} />
      <input ref={galleryInput} type="file" accept="image/*,video/*" multiple hidden onChange={(e) => { void upload(e.target.files); }} />
      {canAdd && !locked && (
        <label className="photo-share">
          <input type="checkbox" checked={share} onChange={(e) => setShare(e.target.checked)} />
          <span>نمایش تصویر برای مشتری در لینک پیگیری</span>
        </label>
      )}
      {hint && canAdd && !locked && <p className="hint">{hint}</p>}
      {photos.length > 0 ? (
        <div className="photo-grid">
          {photos.map((p) => <Thumb key={p.id} photo={p} onOpen={(url) => setViewing({ photo: p, url })} />)}
        </div>
      ) : (
        !hint && <p className="muted small">هنوز عکسی ثبت نشده است.</p>
      )}
      <BottomSheet open={!!viewing} title={viewing ? `عکس ${STAGE_HINT[viewing.photo.stageKey] ?? ""}` : "عکس"} onClose={() => setViewing(null)}>
        {viewing && (
          <>
            {viewing.photo.isVideo
              ? <>
                <video className="photo-full" src={viewing.url} controls playsInline onError={() => setVideoFailed(true)} />
                {videoFailed && <p className="error" role="alert">این فیلم در این مرورگر پخش نمی‌شود. <a href={viewing.url} download>دانلود فیلم</a></p>}
              </>
              : <img className="photo-full" src={viewing.url} alt={viewing.photo.caption ?? ""} />}
            <p className="muted small">{new Intl.DateTimeFormat("fa-IR-u-ca-persian", { dateStyle: "medium", timeStyle: "short" }).format(new Date(viewing.photo.createdAt))}</p>
            <label className="setting-row">
              <span><strong>مشتری این {viewing.photo.isVideo ? "فیلم" : "عکس"} را ببیند</strong><span className="muted small">در صفحه‌ی پیگیری مشتری نشان داده می‌شود.</span></span>
              <input type="checkbox" role="switch" className="switch" checked={viewing.photo.visibleToCustomer} disabled={busy}
                onChange={(e) => toggleShare(viewing.photo, e.target.checked)} />
            </label>
            <SheetOption label={viewing.photo.isVideo ? "حذف فیلم" : "حذف عکس"} tone="danger" disabled={busy} onClick={() => remove(viewing.photo)} />
          </>
        )}
      </BottomSheet>
    </>
  );

  if (bare) return <div className="photos photos-bare" aria-label="عکس‌ها" data-tour="photos">{body}</div>;
  return <section className="card photos" aria-label="عکس‌ها" data-tour="photos">{body}</section>;
}
