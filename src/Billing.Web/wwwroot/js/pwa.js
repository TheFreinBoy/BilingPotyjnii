// PWA «Білінг Потужний»: реєстрація service worker, кнопка встановлення та справжній Web Push
// (сповіщення приходять, навіть коли вкладку закрито). Без inline-скриптів (CSP script-src 'self').
(() => {
  "use strict";
  const root = document.documentElement;
  const hasSW = "serviceWorker" in navigator;
  const meta = name => document.querySelector(`meta[name="${name}"]`)?.content;
  const subscriber = meta("bp-webpush") === "on";
  const pushSupported = hasSW && "PushManager" in window && "Notification" in window;

  // ---------- Service worker ----------
  const ready = hasSW
    ? navigator.serviceWorker.register("/sw.js", { scope: "/" }).then(() => navigator.serviceWorker.ready).catch(() => null)
    : Promise.resolve(null);

  // ---------- Встановлення застосунку ----------
  let deferred = null;
  window.addEventListener("beforeinstallprompt", e => {
    e.preventDefault();
    deferred = e;
    document.querySelectorAll("[data-install]").forEach(b => { b.hidden = false; });
  });
  window.addEventListener("appinstalled", () => {
    deferred = null;
    document.querySelectorAll("[data-install]").forEach(b => { b.hidden = true; });
  });
  document.addEventListener("click", async e => {
    const btn = e.target.closest("[data-install]");
    if (!btn || !deferred) return;
    deferred.prompt();
    try { await deferred.userChoice; } finally { deferred = null; btn.hidden = true; }
  });

  // ---------- Web Push ----------
  function b64ToBytes(s) {
    const pad = "=".repeat((4 - s.length % 4) % 4);
    const raw = atob((s + pad).replace(/-/g, "+").replace(/_/g, "/"));
    return Uint8Array.from(raw, c => c.charCodeAt(0));
  }

  async function api(path, body) {
    const r = await fetch(`/api/me/push${path}`, {
      method: body ? "POST" : "GET",
      credentials: "same-origin",
      headers: body
        ? { "Content-Type": "application/json", Accept: "application/json", RequestVerificationToken: meta("bp-csrf") || "" }
        : { Accept: "application/json" },
      body: body ? JSON.stringify(body) : undefined,
    });
    if (!r.ok) throw new Error(`push api ${r.status}`);
    return r.status === 204 ? null : r.json();
  }

  function render(active) {
    // push.js (опитування) не дублює системні сповіщення й тости, коли працює справжній Web Push.
    if (active) root.dataset.webpush = "on"; else delete root.dataset.webpush;
    const box = document.querySelector("[data-webpush]");
    if (!box) return;
    box.hidden = !pushSupported;
    const granted = pushSupported && Notification.permission === "granted";
    box.querySelector("[data-webpush-on]").hidden = !active;
    box.querySelector("[data-webpush-off]").hidden = !active;
    box.querySelector("[data-webpush-subscribe]").hidden = active || !granted;
    box.querySelector("[data-webpush-hint]").hidden = active;
  }

  async function current() {
    const reg = await ready;
    return reg ? reg.pushManager.getSubscription() : null;
  }

  async function subscribe() {
    const reg = await ready;
    if (!reg) return null;
    const { publicKey } = await api("");
    let sub = await reg.pushManager.getSubscription();
    // Ключ сервера змінився (новий сервер/БД) — стару підписку замінюємо.
    if (sub && sub.options && sub.options.applicationServerKey) {
      const old = new Uint8Array(sub.options.applicationServerKey);
      const now = b64ToBytes(publicKey);
      if (old.length !== now.length || old.some((v, i) => v !== now[i])) { await sub.unsubscribe(); sub = null; }
    }
    if (!sub) sub = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: b64ToBytes(publicKey) });
    await api("/subscribe", sub.toJSON());
    try { sessionStorage.setItem("bp.webpush.synced", "1"); } catch { /* приватний режим */ }
    return sub;
  }

  async function unsubscribe() {
    const sub = await current();
    if (!sub) return;
    try { await api("/unsubscribe", { endpoint: sub.endpoint }); } finally { await sub.unsubscribe(); }
  }

  async function sync() {
    if (!subscriber || !pushSupported) { render(false); return; }
    let sub = await current();
    try {
      // Дозвіл уже є, а підписки немає (або сервер її ще не знає в цій сесії) — оформлюємо тихо.
      if (Notification.permission === "granted" && (!sub || !sessionStorage.getItem("bp.webpush.synced"))) sub = await subscribe();
    } catch { /* push-сервіс недоступний — працює запасне опитування push.js */ }
    render(!!sub && Notification.permission === "granted");
  }

  document.addEventListener("click", async e => {
    if (e.target.closest("[data-push-enable], [data-webpush-subscribe]")) {
      if (!pushSupported) return;
      if (Notification.permission !== "granted") await Notification.requestPermission();
      if (Notification.permission === "granted") {
        try { sessionStorage.removeItem("bp.webpush.synced"); } catch { /* */ }
        await sync();
      } else render(false);
    } else if (e.target.closest("[data-webpush-off]")) {
      try { await unsubscribe(); } finally { render(false); }
    }
  });

  // Вихід із кабінету: прибрати push-підписку цього браузера, щоб наступний користувач не отримував чужих сповіщень.
  document.addEventListener("submit", async e => {
    const form = e.target;
    if (!subscriber || !pushSupported || form.dataset.bpLogout === "done" || !/\/Account\/Logout/i.test(form.getAttribute("action") || "")) return;
    e.preventDefault();
    form.dataset.bpLogout = "done";
    try { await Promise.race([unsubscribe(), new Promise(r => setTimeout(r, 1500))]); } catch { /* вихід важливіший */ }
    try { sessionStorage.removeItem("bp.webpush.synced"); } catch { /* */ }
    form.submit();
  });

  if (hasSW) navigator.serviceWorker.addEventListener("message", e => {
    if (e.data && e.data.type === "bp:resubscribe") { try { sessionStorage.removeItem("bp.webpush.synced"); } catch { /* */ } sync(); }
  });

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", sync); else sync();
})();
