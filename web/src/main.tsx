import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App, { applyTheme } from "./App";
import "./styles.css";
import { installErrorReporting, reportError } from "./errors";

installErrorReporting();

// Push notifications need a service worker (it caches nothing).
if ("serviceWorker" in navigator && import.meta.env.PROD) {
  window.addEventListener("load", () => { navigator.serviceWorker.register("/sw.js").catch(() => {}); });
}

// Light is the default: readable in a bright workshop. Dark stays one tap away in settings.
let saved = "light";
try {
  saved = localStorage.getItem("arte-theme") ?? "light";
} catch {
  /* storage may be blocked */
}
// The customer link (/t, /s) follows the customer's phone: they have no settings page (doc 44).
const customerPage = /^\/[ts]\/[a-z0-9]{6,16}\/?$/.test(location.pathname);
const phoneDark = typeof matchMedia === "function" && matchMedia("(prefers-color-scheme: dark)").matches;
applyTheme(customerPage ? (phoneDark ? "dark" : "light") : saved === "dark" ? "dark" : "light", false);

// React 19 hands render errors here instead of to window.onerror.
createRoot(document.getElementById("root")!, {
  onUncaughtError: (error) => reportError(error),
}).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
