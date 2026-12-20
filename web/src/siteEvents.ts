/** Anonymous funnel events for the signup path (doc 58 §6). Never sends IP, mobile, or form text. */
const VID_KEY = "arte-visitor-id";

export function visitorId(): string {
  try {
    const boot = typeof location !== "undefined" ? new URLSearchParams(location.search).get("vid") : null;
    if (boot && /^[0-9a-f-]{36}$/i.test(boot)) {
      localStorage.setItem(VID_KEY, boot);
      return boot;
    }
    let id = localStorage.getItem(VID_KEY);
    if (!id) {
      id = crypto.randomUUID();
      localStorage.setItem(VID_KEY, id);
    }
    return id;
  } catch {
    return crypto.randomUUID();
  }
}

function attribution() {
  const here = typeof location !== "undefined" ? new URLSearchParams(location.search) : new URLSearchParams();
  let referrerHost: string | null = here.get("ref");
  if (!referrerHost && typeof document !== "undefined" && document.referrer) {
    try { referrerHost = new URL(document.referrer).host || null; } catch { /* ignore */ }
  }
  const device = typeof window !== "undefined" && window.matchMedia("(max-width: 768px)").matches ? "mobile" : "desktop";
  return {
    visitorId: visitorId(),
    utmSource: here.get("utm_source"),
    utmMedium: here.get("utm_medium"),
    utmCampaign: here.get("utm_campaign"),
    referrerHost,
    device,
  };
}

const queue: Record<string, unknown>[] = [];
let flushTimer: ReturnType<typeof setTimeout> | null = null;

export function track(name: string, placement?: string) {
  const a = attribution();
  queue.push({
    name,
    visitorId: a.visitorId,
    utmSource: a.utmSource,
    utmMedium: a.utmMedium,
    utmCampaign: a.utmCampaign,
    referrerHost: a.referrerHost,
    device: a.device,
    placement: placement ?? null,
  });
  if (flushTimer) return;
  flushTimer = setTimeout(() => { flushTimer = null; void flush(); }, 800);
}

let siteToken: { value: string; at: number } | null = null;
async function getToken(): Promise<string | null> {
  if (siteToken && Date.now() - siteToken.at < 20 * 60_000) return siteToken.value;
  try {
    const r = await fetch("/api/v1/public/events/token");
    if (!r.ok) return null;
    const j = (await r.json()) as { token?: string };
    if (!j.token) return null;
    siteToken = { value: j.token, at: Date.now() };
    return j.token;
  } catch { return null; }
}

async function flush() {
  if (queue.length === 0) return;
  const events = queue.splice(0, 20);
  const token = await getToken();
  if (!token) return; // no token, no event: analytics must never break the app
  try {
    await fetch("/api/v1/public/events", {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Site-Token": token },
      body: JSON.stringify({ events }),
      keepalive: true,
      credentials: "same-origin",
    });
  } catch { /* analytics must never break the app */ }
}

if (typeof document !== "undefined") {
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "hidden") void flush();
  });
}
