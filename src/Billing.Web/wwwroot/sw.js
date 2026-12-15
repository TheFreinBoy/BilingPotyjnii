// Service worker «Білінг Потужний» (PWA).
// • Статика (css/js/img) — cache-first із версіонуванням кешу; URL з ?v=хеш змінюються з кожним релізом.
// • HTML-сторінки НЕ кешуються (там персональні дані): мережа, а без мережі — offline.html.
// • API та POST не перехоплюються.
// • Web Push: показ системного сповіщення та відкриття кабінету по кліку.
const VERSION = "bp-v1";
const STATIC = `${VERSION}-static`;
const PRECACHE = [
  "/offline.html", "/css/site.css", "/css/theme.css", "/js/theme.js", "/js/offline.js",
  "/img/favicon.svg", "/img/error.svg", "/img/icons/icon-192.png", "/img/icons/icon-512.png",
];

self.addEventListener("install", event => {
  event.waitUntil(caches.open(STATIC).then(c => c.addAll(PRECACHE)).then(() => self.skipWaiting()));
});

self.addEventListener("activate", event => {
  event.waitUntil((async () => {
    const keys = await caches.keys();
    await Promise.all(keys.filter(k => !k.startsWith(VERSION)).map(k => caches.delete(k)));
    await self.clients.claim();
  })());
});

function isStatic(url) {
  return url.origin === self.location.origin && /^\/(css|js|img|lib)\//.test(url.pathname) || url.pathname === "/manifest.webmanifest";
}

self.addEventListener("fetch", event => {
  const req = event.request;
  if (req.method !== "GET") return;
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;

  if (req.mode === "navigate") {
    // Особисті сторінки — лише з мережі; кешується тільки нейтральна offline-сторінка.
    event.respondWith(fetch(req).catch(() => caches.match("/offline.html")));
    return;
  }
  if (isStatic(url)) {
    event.respondWith((async () => {
      const cache = await caches.open(STATIC);
      const hit = await cache.match(req);
      const refresh = fetch(req).then(res => {
        if (res.ok && res.type === "basic") cache.put(req, res.clone());
        return res;
      });
      // ?v=хеш (asp-append-version) — незмінний файл: cache-first. Без версії — stale-while-revalidate.
      if (hit) { if (!url.searchParams.has("v")) event.waitUntil(refresh.catch(() => {})); return hit; }
      return refresh;
    })());
  }
});

self.addEventListener("push", event => {
  let data = {};
  try { data = event.data ? event.data.json() : {}; } catch { data = { title: "Білінг Потужний", body: event.data ? event.data.text() : "" }; }
  const title = data.title || "Білінг Потужний";
  event.waitUntil(self.registration.showNotification(title, {
    body: data.body || "",
    tag: data.tag || undefined,
    renotify: !!data.tag,
    icon: "/img/icons/icon-192.png",
    badge: "/img/icons/maskable-192.png",
    lang: "uk",
    data: { url: data.url || "/Cabinet/Notifications" },
  }));
});

self.addEventListener("notificationclick", event => {
  event.notification.close();
  const target = new URL((event.notification.data && event.notification.data.url) || "/Cabinet/Notifications", self.location.origin).href;
  event.waitUntil((async () => {
    const wins = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    for (const w of wins) {
      if (new URL(w.url).origin === self.location.origin && "focus" in w) {
        await w.focus();
        if ("navigate" in w) return w.navigate(target);
        return;
      }
    }
    return self.clients.openWindow(target);
  })());
});

// Браузер замінив підписку (наприклад, після закінчення терміну) — повідомляємо сторінки, щоб переоформили.
self.addEventListener("pushsubscriptionchange", event => {
  event.waitUntil(self.clients.matchAll({ type: "window" }).then(ws => ws.forEach(w => w.postMessage({ type: "bp:resubscribe" }))));
});
