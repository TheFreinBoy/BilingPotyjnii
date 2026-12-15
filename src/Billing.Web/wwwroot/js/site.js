// Billing · клієнтські сценарії. Без inline-скриптів (CSP script-src 'self').
(function () {
  "use strict";

  // ---------- Діалог підтвердження критичних дій (NFR-U-3) ----------
  const dialog = document.getElementById("confirm-dialog");
  function confirmAction(message, title, okText, danger) {
    if (!dialog || typeof dialog.showModal !== "function") return Promise.resolve(window.confirm(message));
    dialog.querySelector("[data-confirm-title]").textContent = title || dialog.dataset.defaultTitle;
    dialog.querySelector("[data-confirm-text]").textContent = message;
    const ok = dialog.querySelector("[data-confirm-ok]");
    ok.textContent = okText || dialog.dataset.defaultOk;
    ok.className = "btn " + (danger ? "btn-danger" : "btn-primary");
    return new Promise(resolve => {
      const done = value => { dialog.close(); resolve(value); };
      ok.onclick = () => done(true);
      dialog.querySelector("[data-confirm-cancel]").onclick = () => done(false);
      dialog.oncancel = e => { e.preventDefault(); done(false); };
      dialog.showModal();
      ok.focus();
    });
  }

  document.addEventListener("submit", async e => {
    const form = e.target;
    const submitter = e.submitter;
    const source = submitter && submitter.dataset.confirm ? submitter : form;
    if (source.dataset.confirm && !form.dataset.confirmed) {
      e.preventDefault();
      const ok = await confirmAction(source.dataset.confirm, source.dataset.confirmTitle, source.dataset.confirmOk, source.dataset.confirmDanger !== undefined);
      if (!ok) return;
      form.dataset.confirmed = "1";
      if (submitter && submitter.name) {
        const hidden = document.createElement("input");
        hidden.type = "hidden"; hidden.name = submitter.name; hidden.value = submitter.value;
        form.appendChild(hidden);
      }
      if (submitter && submitter.formAction && submitter.hasAttribute("formaction")) form.action = submitter.formAction;
      form.submit();
      return;
    }
    // Захист від подвійного натискання: кнопки блокуються після відправлення.
    if (form.dataset.noDisable !== undefined) return;
    setTimeout(() => form.querySelectorAll("button[type=submit], button:not([type])").forEach(b => b.disabled = true), 0);
  });

  // ---------- Перемикач, що одразу надсилає форму ----------
  document.querySelectorAll("[data-autosubmit]").forEach(el => el.addEventListener("change", () => el.form.requestSubmit()));

  // ---------- Автозакриття flash-повідомлень ----------
  document.querySelectorAll("[data-autohide]").forEach(el => setTimeout(() => { el.classList.add("hide"); setTimeout(() => el.remove(), 450); }, 8000));

  // ---------- Пошук абонента без перезавантаження (NFR-U-4) ----------
  const search = document.querySelector("[data-support-search]");
  if (search) {
    const target = document.querySelector(search.dataset.target);
    const template = document.getElementById("search-row");
    let timer, controller;
    const run = () => {
      const q = search.value.trim();
      if (q.length < 2) { target.innerHTML = ""; return; }
      if (controller) controller.abort();
      controller = new AbortController();
      fetch(search.dataset.supportSearch + "?q=" + encodeURIComponent(q), { signal: controller.signal, headers: { Accept: "application/json" } })
        .then(r => r.ok ? r.json() : [])
        .then(items => {
          target.innerHTML = "";
          if (!items.length) {
            const tr = document.createElement("tr");
            tr.innerHTML = "<td colspan='5' class='empty'></td>";
            tr.firstChild.textContent = search.dataset.empty;
            target.appendChild(tr);
            return;
          }
          items.forEach(i => {
            const row = template.content.cloneNode(true);
            row.querySelector("[data-f=phone]").textContent = i.phone;
            row.querySelector("[data-f=name]").textContent = i.name;
            row.querySelector("[data-f=tariff]").textContent = i.tariff || "—";
            row.querySelector("[data-f=balance]").textContent = Number(i.balance).toFixed(2) + " ₴";
            const link = row.querySelector("[data-f=link]");
            link.href = link.getAttribute("href").replace("__id__", i.id);
            if (i.isBlocked) row.querySelector("[data-f=blocked]").hidden = false;
            target.appendChild(row);
          });
        })
        .catch(() => { });
    };
    search.addEventListener("input", () => { clearTimeout(timer); timer = setTimeout(run, 200); });
    if (search.value) run();
  }

  // ---------- Симулятор тарифів (перерахунок < 1 с, NFR-P-2) ----------
  const sim = document.querySelector("[data-simulator]");
  if (sim) {
    const out = document.querySelector(sim.dataset.target);
    const tpl = document.getElementById("sim-card");
    const money = v => Number(v).toFixed(2) + " ₴";
    let timer;
    const update = () => {
      const val = n => Number(sim.querySelector(`[name=${n}]`).value);
      sim.querySelectorAll("[data-show]").forEach(s => {
        const input = sim.querySelector(`[name=${s.dataset.show}]`);
        s.textContent = s.dataset.unit === "gb" ? (input.value / 1024).toFixed(1) + " " + (s.dataset.label || "") : input.value + " " + (s.dataset.label || "");
      });
      clearTimeout(timer);
      timer = setTimeout(() => {
        fetch(sim.dataset.simulator, {
          method: "POST",
          headers: { "Content-Type": "application/json", Accept: "application/json" },
          body: JSON.stringify({ dataMb: val("DataMb"), minutes: val("Minutes"), sms: val("Sms"), roamingMb: val("RoamingMb") })
        }).then(r => r.ok ? r.json() : []).then(list => {
          out.innerHTML = "";
          list.forEach((r, i) => {
            const c = tpl.content.cloneNode(true);
            c.querySelector("[data-f=rank]").textContent = "#" + (i + 1);
            c.querySelector("[data-f=name]").textContent = r.name;
            c.querySelector("[data-f=total]").textContent = money(r.total);
            c.querySelector("[data-f=sub]").textContent = money(r.subscription);
            c.querySelector("[data-f=extra]").textContent = money(r.extra + r.roaming);
            c.querySelector("[data-f=reason]").textContent = r.reason;
            const saving = c.querySelector("[data-f=saving]");
            if (r.isCurrent) { saving.textContent = sim.dataset.currentLabel; saving.className = "badge badge-primary"; }
            else if (r.savings !== null && r.savings > 0) { saving.textContent = "−" + money(r.savings); saving.className = "badge badge-success"; }
            else saving.remove();
            const link = c.querySelector("[data-f=link]");
            link.href = link.getAttribute("href").replace("__id__", r.id);
            if (r.isCurrent) link.remove();
            out.appendChild(c);
          });
        }).catch(() => { });
      }, 150);
    };
    sim.addEventListener("input", update);
    update();
  }

  // ---------- Копіювання коду (термінал, SMS-симулятор) ----------
  document.querySelectorAll("[data-copy]").forEach(b => b.addEventListener("click", () => {
    navigator.clipboard && navigator.clipboard.writeText(b.dataset.copy);
    b.textContent = b.dataset.copied || "✓";
  }));

  // ---------- Друк картки абонента ----------
  document.querySelectorAll("[data-print]").forEach(b => b.addEventListener("click", () => window.print()));
// ================= Анімації та мікровзаємодії =================
  const reduce = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const fine = window.matchMedia("(pointer: fine)").matches;

  // Мобільне меню
  document.querySelectorAll("[data-nav-toggle]").forEach(b => b.addEventListener("click", () => document.body.classList.toggle("nav-open")));
  document.addEventListener("click", e => {
    if (document.body.classList.contains("nav-open") && !e.target.closest(".sidebar, [data-nav-toggle]")) document.body.classList.remove("nav-open");
  });

  // Порядкові індекси для каскадної появи
  document.querySelectorAll("[data-stagger]").forEach(g => Array.from(g.children).forEach((c, i) => c.style.setProperty("--i", i)));
  document.querySelectorAll(".bars").forEach(g => Array.from(g.children).forEach((c, i) => c.style.setProperty("--i", i)));
  document.querySelectorAll(".table tbody").forEach(tb => Array.from(tb.rows).slice(0, 20).forEach((r, i) => r.style.animationDelay = (i * 30) + "ms"));

  // Хвиля від натискання на кнопку
  document.addEventListener("pointerdown", e => {
    const btn = e.target.closest(".btn");
    if (!btn || reduce) return;
    const rect = btn.getBoundingClientRect();
    const size = Math.max(rect.width, rect.height);
    const r = document.createElement("span");
    r.className = "ripple";
    r.style.width = r.style.height = size + "px";
    r.style.left = (e.clientX - rect.left - size / 2) + "px";
    r.style.top = (e.clientY - rect.top - size / 2) + "px";
    btn.appendChild(r);
    setTimeout(() => r.remove(), 700);
  });

  if (!reduce && fine) {
    // Світлова пляма, що слідує за курсором по картці
    document.addEventListener("pointermove", e => {
      const card = e.target.closest && e.target.closest(".card");
      if (!card) return;
      const r = card.getBoundingClientRect();
      card.style.setProperty("--mx", (e.clientX - r.left) + "px");
      card.style.setProperty("--my", (e.clientY - r.top) + "px");
    }, { passive: true });

    // Легкий 3D-нахил
    document.querySelectorAll("[data-tilt]").forEach(el => {
      el.style.transition = "transform .25s cubic-bezier(.22,1,.36,1)";
      el.addEventListener("pointermove", e => {
        const r = el.getBoundingClientRect();
        const x = (e.clientX - r.left) / r.width - .5, y = (e.clientY - r.top) / r.height - .5;
        el.style.transform = "perspective(900px) rotateX(" + (-y * 7) + "deg) rotateY(" + (x * 9) + "deg) translateY(-3px)";
      });
      el.addEventListener("pointerleave", () => el.style.transform = "");
    });
  }

  // Плавний підрахунок чисел (баланс, бали, ціни, показники)
  const numRe = /-?\d[\d\s\u00a0\u202f]*(?:[.,]\d+)?/;
  function countUp(el) {
    if (el.dataset.counted) return;
    el.dataset.counted = "1";
    const node = Array.from(el.childNodes).find(n => n.nodeType === 3 && numRe.test(n.textContent));
    if (!node) return;
    const text = node.textContent, m = text.match(numRe);
    const raw = m[0].trim();
    const decSep = /[.,]\d+$/.test(raw) ? raw.match(/([.,])\d+$/)[1] : null;
    const decimals = decSep ? raw.length - raw.lastIndexOf(decSep) - 1 : 0;
    const groupSep = (raw.match(/[\s\u00a0\u202f]/) || [""])[0];
    const intPart = decSep ? raw.slice(0, raw.lastIndexOf(decSep)) : raw;
    const target = parseFloat(intPart.replace(/[^\d-]/g, "") + (decSep ? "." + raw.slice(raw.lastIndexOf(decSep) + 1) : ""));
    if (!isFinite(target) || Math.abs(target) < 1) return;
    const fmt = v => {
      let [i, d] = Math.abs(v).toFixed(decimals).split(".");
      if (groupSep) i = i.replace(/\B(?=(\d{3})+(?!\d))/g, groupSep);
      return (v < 0 ? "-" : "") + i + (decimals ? decSep + d : "");
    };
    const before = text.slice(0, m.index) + text.slice(m.index).match(/^\s*/)[0];
    const after = text.slice(m.index + m[0].length);
    const trailing = m[0].match(/\s*$/)[0];
    const start = performance.now(), dur = 1100;
    const step = t => {
      const k = Math.min(1, (t - start) / dur), e = 1 - Math.pow(1 - k, 4);
      node.textContent = before + fmt(target * e) + trailing + after;
      if (k < 1) requestAnimationFrame(step); else node.textContent = text;
    };
    requestAnimationFrame(step);
  }
  const counters = document.querySelectorAll("[data-count], .stat-value:not(.sm), .tariff-card .price");
  if (!reduce && "IntersectionObserver" in window) {
    const io = new IntersectionObserver(entries => entries.forEach(en => { if (en.isIntersecting) { countUp(en.target); io.unobserve(en.target); } }), { threshold: .3 });
    counters.forEach(c => io.observe(c));
    // Поява великих блоків при прокручуванні
    const rv = new IntersectionObserver(entries => entries.forEach(en => { if (en.isIntersecting) { en.target.classList.add("in"); rv.unobserve(en.target); } }), { threshold: .1 });
    document.querySelectorAll(".reveal").forEach(el => rv.observe(el));
  } else {
    document.querySelectorAll(".reveal").forEach(el => el.classList.add("in"));
  }
})();

// Меню мови (🌐): закривається кліком поза ним або клавішею Esc.
(function () {
  const menus = document.querySelectorAll("[data-lang-menu]");
  if (!menus.length) return;
  document.addEventListener("click", e => {
    menus.forEach(m => { if (m.open && !m.contains(e.target)) m.open = false; });
  });
  document.addEventListener("keydown", e => {
    if (e.key === "Escape") menus.forEach(m => { if (m.open) { m.open = false; m.querySelector("summary")?.focus(); } });
  });
})();
