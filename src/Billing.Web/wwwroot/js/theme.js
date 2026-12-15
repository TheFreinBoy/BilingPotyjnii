// Тема інтерфейсу: виконується синхронно в <head>, щоб не було «спалаху» світлої теми.
// Пріоритет: cookie theme (сервер уже поставив data-theme) → localStorage → prefers-color-scheme.
(function () {
  var root = document.documentElement;
  var KEY = "theme";
  var media = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;

  function stored() {
    try { var v = localStorage.getItem(KEY); return v === "dark" || v === "light" ? v : null; } catch (e) { return null; }
  }
  function apply(theme) {
    root.setAttribute("data-theme", theme);
    var meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.setAttribute("content", theme === "dark" ? "#11131a" : "#c8f03c");
  }
  function save(theme) {
    try { localStorage.setItem(KEY, theme); } catch (e) { /* приватний режим */ }
    document.cookie = KEY + "=" + theme + "; path=/; max-age=31536000; SameSite=Lax" + (location.protocol === "https:" ? "; Secure" : "");
  }

  var explicit = root.getAttribute("data-theme") || stored();
  apply(explicit || (media && media.matches ? "dark" : "light"));
  // Якщо вибір є лише в localStorage (наприклад, cookie видалено) — відновити cookie для сервера.
  if (stored() && !/(^|; )theme=/.test(document.cookie)) save(stored());

  // Без явного вибору — стежимо за системною темою.
  if (media && media.addEventListener)
    media.addEventListener("change", function (e) { if (!stored()) apply(e.matches ? "dark" : "light"); });

  document.addEventListener("DOMContentLoaded", function () {
    document.querySelectorAll("[data-theme-toggle]").forEach(function (btn) {
      function label() {
        var dark = root.getAttribute("data-theme") === "dark";
        var text = dark ? btn.getAttribute("data-label-light") : btn.getAttribute("data-label-dark");
        if (text) { btn.setAttribute("aria-label", text); btn.setAttribute("title", text); }
        btn.setAttribute("aria-pressed", dark ? "true" : "false");
      }
      label();
      btn.addEventListener("click", function () {
        var next = root.getAttribute("data-theme") === "dark" ? "light" : "dark";
        var swap = function () { apply(next); save(next); document.querySelectorAll("[data-theme-toggle]").forEach(function (b) { b.dispatchEvent(new Event("theme:changed")); }); };
        if (document.startViewTransition && !window.matchMedia("(prefers-reduced-motion: reduce)").matches) document.startViewTransition(swap);
        else swap();
      });
      btn.addEventListener("theme:changed", label);
    });
  });
})();
