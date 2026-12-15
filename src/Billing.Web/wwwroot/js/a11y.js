// Доступність (NFR-U-1, WCAG 2.1 AA): семантичні атрибути, яких не дає розмітка або site.js.
(function () {
  "use strict";

  // 2.4.8 / 4.1.2: активний пункт навігації оголошується як «поточна сторінка».
  document.querySelectorAll(".nav a.active").forEach(a => a.setAttribute("aria-current", "page"));

  // 4.1.2: кнопка мобільного меню повідомляє, відкрито меню чи ні, і якою областю керує.
  const sidebar = document.querySelector(".sidebar");
  const toggles = document.querySelectorAll("[data-nav-toggle]");
  if (sidebar && toggles.length) {
    if (!sidebar.id) sidebar.id = "sidebar";
    const sync = () => toggles.forEach(b => b.setAttribute("aria-expanded", document.body.classList.contains("nav-open") ? "true" : "false"));
    toggles.forEach(b => b.setAttribute("aria-controls", sidebar.id));
    sync();
    new MutationObserver(sync).observe(document.body, { attributes: true, attributeFilter: ["class"] });
    // 2.1.2: меню закривається з клавіатури (Esc) і фокус повертається на кнопку.
    document.addEventListener("keydown", e => {
      if (e.key === "Escape" && document.body.classList.contains("nav-open")) {
        document.body.classList.remove("nav-open");
        toggles[0].focus();
      }
    });
  }

  // 1.3.1: таблиці даних отримують доступну назву з найближчого заголовка картки чи сторінки.
  let n = 0;
  document.querySelectorAll("table").forEach(t => {
    if (t.caption || t.hasAttribute("aria-label") || t.hasAttribute("aria-labelledby")) return;
    const scope = t.closest(".card, section, main");
    const h = scope && scope.querySelector("h1, h2, h3");
    if (!h) return;
    if (!h.id) h.id = "tbl-h-" + (++n);
    t.setAttribute("aria-labelledby", h.id);
  });
})();
