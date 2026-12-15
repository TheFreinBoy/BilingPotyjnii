using System.Security.Cryptography;
using System.Text;
using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Web.Api;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Billing.Web.Pages.Gateway;

/// <summary>
/// Симулятор крипто-провайдера (навчальний): демо-адреса, сума в активі, таймер фіксації курсу та кнопка
/// «Симулювати надходження», що надсилає підписаний callback у білінг. Не гаманець і не біржа — ключів не просить.
/// </summary>
[Authorize(Policy = Policies.Subscriber)]
public class CryptoModel(CryptoPaymentService crypto, PaymentService payments, IOptions<GatewayOptions> options) : AppPage
{
    [FromRoute] public int Id { get; set; }
    public CryptoInvoice Invoice { get; private set; } = null!;
    public Invoice Main { get; private set; } = null!;
    public CryptoInvoiceStatus Status { get; private set; }
    public int SecondsLeft { get; private set; }
    public string QrSvg { get; private set; } = "";

    private async Task LoadAsync()
    {
        Invoice = await crypto.GetAsync(Id, UserId);
        Main = await payments.GetInvoiceAsync(Invoice.InvoiceId, UserId);
        Status = crypto.EffectiveStatus(Invoice);
        SecondsLeft = Math.Max(0, (int)(Invoice.ExpiresAt - DateTime.UtcNow).TotalSeconds);
        QrSvg = DemoCode(Invoice.Address);
    }

    public Task<IActionResult> OnGetAsync() => Run(async () => { await LoadAsync(); return Page(); });

    /// <summary>«Надходження» від провайдера: підписаний callback → спільний ідемпотентний шлях білінгу.</summary>
    public Task<IActionResult> OnPostSimulateAsync() => Run(async () =>
    {
        await LoadAsync();
        var outcome = await DeliverAsync();
        Flash(outcome switch
        {
            CallbackOutcome.Applied => T["crypto.applied", Fmt.Money(Invoice.AmountUah)],
            CallbackOutcome.Duplicate => T["gateway.replayed"],
            _ => T["crypto.declined"],
        }, outcome == CallbackOutcome.Applied ? "success" : outcome == CallbackOutcome.Duplicate ? "info" : "error");
        return Redirect($"/gateway/crypto/{Id}");
    });

    /// <summary>Повторна доставка того самого callback — баланс не змінюється (BILL-17).</summary>
    public Task<IActionResult> OnPostReplayAsync() => OnPostSimulateAsync();

    private async Task<CallbackOutcome> DeliverAsync()
    {
        var hash = CryptoPaymentService.SimulatedTxHash(Invoice);
        var signature = SimulatedPaymentGateway.Sign(CryptoCallbackApiController.Payload(Invoice.Id, hash, Invoice.CryptoAmount), options.Value.Secret);
        // Перевірка підпису тим самим кодом, що й у POST /api/payments/crypto/callback.
        if (!SimulatedPaymentGateway.Verify(CryptoCallbackApiController.Payload(Invoice.Id, hash, Invoice.CryptoAmount), signature, options.Value.Secret))
            return CallbackOutcome.Declined;
        return await crypto.HandleDepositAsync(Invoice.Id, hash, Invoice.CryptoAmount);
    }

    /// <summary>Декоративний «QR-подібний» блок 25×25 з хешу адреси. Не сканується — лише візуальна підказка.</summary>
    public static string DemoCode(string text)
    {
        const int n = 25, cell = 8;
        var bits = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {n * cell} {n * cell}\" class=\"crypto-code\" role=\"img\" aria-label=\"demo\">");
        sb.Append($"<rect width=\"{n * cell}\" height=\"{n * cell}\" fill=\"#fff\"/>");
        static bool Finder(int x, int y, int n) => (x < 7 && y < 7) || (x >= n - 7 && y < 7) || (x < 7 && y >= n - 7);
        for (var y = 0; y < n; y++)
        for (var x = 0; x < n; x++)
        {
            bool on;
            if (Finder(x, y, n))
            {
                var lx = x < 7 ? x : x - (n - 7);
                var ly = y < 7 ? y : y - (n - 7);
                on = lx is 0 or 6 || ly is 0 or 6 || (lx is >= 2 and <= 4 && ly is >= 2 and <= 4);
            }
            else
            {
                var i = (y * n + x) * 7;
                on = ((bits[(i / 8) % bits.Length] >> (i % 8)) & 1) == 1;
            }
            if (on) sb.Append($"<rect x=\"{x * cell}\" y=\"{y * cell}\" width=\"{cell}\" height=\"{cell}\" fill=\"#14161f\"/>");
        }
        sb.Append("</svg>");
        return sb.ToString();
    }
}
