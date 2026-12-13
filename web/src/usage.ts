import { getAccessToken } from "./api";

const MAX_BATCH = 50;
const FLUSH_MS = 30_000;
const APP_VERSION = "0.1.0";

type UsageName = "screen_view" | "flow_start" | "flow_step" | "flow_done" | "flow_abandon";

type EventBody = {
  eventId: string;
  sessionId: string;
  occurredAt: string;
  name: UsageName;
  screen?: string;
  flow?: string;
  step?: string;
  durationMs?: number;
  device: string;
  appVersion: string;
};

let sessionId = "";
let buffer: EventBody[] = [];
let started = false;
let lastScreen: { at: number } | null = null;

function deviceKind(): "phone" | "tablet" | "desktop" {
  const w = window.innerWidth;
  if (w <= 767) return "phone";
  if (w <= 1023) return "tablet";
  return "desktop";
}

function enqueue(partial: Omit<EventBody, "eventId" | "sessionId" | "occurredAt" | "appVersion" | "device">) {
  if (!sessionId) sessionId = crypto.randomUUID();
  buffer.push({
    eventId: crypto.randomUUID(),
    sessionId,
    occurredAt: new Date().toISOString(),
    appVersion: APP_VERSION,
    device: deviceKind(),
    ...partial,
  });
  if (buffer.length >= MAX_BATCH) void flush(false);
}

/** Records how long the previous screen stayed open. Never throws. */
export function trackScreen(screen: string) {
  const now = Date.now();
  const durationMs = lastScreen ? Math.max(0, Math.min(now - lastScreen.at, 86_400_000)) : undefined;
  enqueue({ name: "screen_view", screen, durationMs });
  lastScreen = { at: now };
}

/** Intake (and later flows). Fire-and-forget; the UI does not wait. */
export function trackFlow(name: Exclude<UsageName, "screen_view">, flow: string, step?: string) {
  enqueue({ name, flow, step, screen: flow });
}

export function startUsage() {
  if (started || typeof window === "undefined") return;
  started = true;
  sessionId = crypto.randomUUID();
  window.setInterval(() => { void flush(false); }, FLUSH_MS);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "hidden") void flush(true);
  });
}

async function flush(keepalive: boolean) {
  const token = getAccessToken();
  if (!token || buffer.length === 0) return;
  const events = buffer.splice(0, MAX_BATCH);
  try {
    await fetch("/api/v1/usage/events", {
      method: "POST",
      keepalive,
      credentials: "same-origin",
      headers: {
        "Content-Type": "application/json",
        Authorization: `Bearer ${token}`,
      },
      body: JSON.stringify({ events }),
    });
  } catch {
    // Silent: a failed log must not block the workshop.
  }
}
