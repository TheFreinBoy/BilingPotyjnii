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
  document.querySelectorAll("[data-autohide]").forEach(el => setTimeout(() => el.remove(), 8000));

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
})();
