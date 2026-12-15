// Сторінки персоналу. CSP забороняє inline-скрипти, тому вся поведінка — тут.
(() => {
  "use strict";
  // Тікет: поле «Рішення» обов'язкове лише для фінальних статусів.
  document.querySelectorAll("[data-resolution-for]").forEach(field => {
    const select = document.getElementById(field.dataset.resolutionFor);
    if (!select) return;
    const sync = () => { field.required = select.value === "Resolved" || select.value === "Rejected"; };
    select.addEventListener("change", sync);
    sync();
  });
})();
