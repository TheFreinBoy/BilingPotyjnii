// Таймер фіксації курсу на сторінці симулятора крипто-провайдера (/gateway/crypto/{id}).
(() => {
  "use strict";
  document.querySelectorAll("[data-countdown]").forEach(el => {
    let left = Number(el.dataset.countdown) || 0;
    const tick = () => {
      el.textContent = `${Math.floor(left / 60)}:${String(left % 60).padStart(2, "0")}`;
      if (left <= 0) { el.closest(".crypto-timer")?.classList.add("expired"); clearInterval(id); setTimeout(() => location.reload(), 800); return; }
      left--;
    };
    const id = setInterval(tick, 1000);
    tick();
  });
})();
