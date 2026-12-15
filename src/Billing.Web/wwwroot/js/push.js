// Браузерні push-сповіщення абонента (Spec #18): опитування /api/me/notifications кожні 15 с,
// показ системного Notification (якщо дозволено) і внутрішньосторінкового тосту.
// Підключається в _Layout лише для ролі «Абонент». Без inline-скриптів (CSP script-src 'self').
(() => {
  "use strict";
  const ENDPOINT = "/api/me/notifications";
  const PERIOD_MS = 15000;
  const KEY = "bp.push.lastId";
  const supported = "Notification" in window;
  let lastId = null;
  let timer = null;

  function status() {
    const el = document.querySelector("[data-push-status]");
    if (!el) return;
    const state = !supported ? "unsupported" : Notification.permission;
    el.textContent = state === "granted" ? el.dataset.granted
      : state === "denied" ? el.dataset.denied
      : state === "unsupported" ? el.dataset.unsupported : "";
    const btn = document.querySelector("[data-push-enable]");
    if (btn) btn.hidden = state === "granted" || state === "unsupported";
  }

  function stack() {
    let s = document.querySelector(".push-stack");
    if (!s) {
      s = document.createElement("div");
      s.className = "push-stack";
      s.setAttribute("role", "status");
      s.setAttribute("aria-live", "polite");
      document.body.appendChild(s);
    }
    return s;
  }

  function toast(item) {
    const t = document.createElement("a");
    t.className = "push-toast";
    t.href = "/Cabinet/Notifications";
    const title = document.createElement("strong");
    title.textContent = item.title;
    const body = document.createElement("span");
    body.textContent = item.body;
    t.append(title, body);
    stack().appendChild(t);
    requestAnimationFrame(() => t.classList.add("show"));
    setTimeout(() => { t.classList.remove("show"); setTimeout(() => t.remove(), 400); }, 8000);
  }

  function badge(unread) {
    const bell = document.querySelector('.icon-btn[href="/Cabinet/Notifications"]');
    if (!bell) return;
    let dot = bell.querySelector(".dot-badge");
    if (unread && !dot) { dot = document.createElement("span"); dot.className = "dot-badge"; bell.appendChild(dot); }
    if (dot) dot.hidden = !unread;
  }

  function show(item) {
    // Працює справжній Web Push (pwa.js + sw.js) — сповіщення вже показав service worker, не дублюємо.
    if (document.documentElement.dataset.webpush === "on") return;
    toast(item);
    if (supported && Notification.permission === "granted") {
      try { new Notification(item.title, { body: item.body, tag: "bp-" + item.id }); } catch { /* мобільні браузери без конструктора */ }
    }
  }

  async function poll() {
    try {
      const url = lastId === null ? ENDPOINT : `${ENDPOINT}?after=${encodeURIComponent(lastId)}`;
      const r = await fetch(url, { credentials: "same-origin", headers: { Accept: "application/json" } });
      if (!r.ok || !(r.headers.get("content-type") || "").includes("json")) return;
      const data = await r.json();
      if (lastId !== null) data.items.forEach(show);
      lastId = Math.max(data.lastId, lastId ?? 0);
      try { sessionStorage.setItem(KEY, String(lastId)); } catch { /* приватний режим */ }
      badge(data.unread);
    } catch { /* мережа недоступна — повторимо за 15 с */ }
  }

  function start() {
    const saved = Number(sessionStorage.getItem(KEY));
    if (Number.isFinite(saved) && saved > 0) lastId = saved;
    poll();
    timer = setInterval(() => { if (!document.hidden) poll(); }, PERIOD_MS);
    document.addEventListener("visibilitychange", () => { if (!document.hidden) poll(); });
  }

  document.addEventListener("click", async e => {
    const btn = e.target.closest("[data-push-enable]");
    if (!btn || !supported) return;
    e.preventDefault();
    try { await Notification.requestPermission(); } finally { status(); }
  });

  document.addEventListener("DOMContentLoaded", () => { status(); if (!timer) start(); });
})();
