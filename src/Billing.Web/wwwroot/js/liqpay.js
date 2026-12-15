// Автоматичний перехід на сторінку оплати LiqPay (форма з data/signature). Окремий файл — CSP не дозволяє inline-скрипти.
(function () {
  const form = document.querySelector("form[data-liqpay-autosubmit]");
  if (!form) return;
  window.setTimeout(() => form.submit(), 600);
})();
