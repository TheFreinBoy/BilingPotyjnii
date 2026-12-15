using System.Globalization;
using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Billing.Web.Pages.Gateway;

/// <summary>
/// Сторінка зовнішнього платіжного шлюзу (симулятор sandbox). Дані картки обробляє лише «шлюз»
/// і не передає в білінг; білінг отримує тільки результат (callback) з ідентифікатором операції.
/// </summary>
public class CheckoutModel(BillingDbContext db, PaymentService payments, IOptions<GatewayOptions> options) : AppPage
{
    [FromRoute] public int AttemptId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Sig { get; set; }
    public PaymentAttempt? Attempt { get; private set; }
    public Invoice? Invoice { get; private set; }
    public bool Done { get; private set; }
    public bool Success { get; private set; }
    public string? ResultMessage { get; private set; }
    public string ReturnUrl => Invoice is null ? "/" : $"/Cabinet/Invoice?id={Invoice.Id}";

    private async Task<bool> LoadAsync()
    {
        Attempt = await db.PaymentAttempts.FirstOrDefaultAsync(a => a.Id == AttemptId);
        if (Attempt is null) return false;
        var invoice = await db.Invoices.FirstAsync(i => i.Id == Attempt.InvoiceId);
        var payload = $"{Attempt.Id}|{invoice.Amount.ToString("0.00", CultureInfo.InvariantCulture)}";
        if (!SimulatedPaymentGateway.Verify(payload, Sig ?? "", options.Value.Secret)) return false;
        Invoice = invoice;
        if (Attempt.Status != AttemptStatus.Pending)
        {
            Done = true;
            Success = Attempt.Status == AttemptStatus.Succeeded;
            ResultMessage = Success ? T["gateway.success"] : T["gateway.declined", Attempt.Error ?? ""];
        }
        return true;
    }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAsync(string? cardNumber, string? expiry, string? cvv, string? outcome)
    {
        if (!await LoadAsync() || Done) return Page();
        var (ok, error) = Attempt!.Channel == PaymentChannel.Card
            ? SimulatedPaymentGateway.Authorize(cardNumber ?? "", expiry ?? "", cvv ?? "")
            : outcome == "approve" ? (true, null) : (false, "Платіж скасовано у гаманці");
        var providerTx = ok ? $"SBX-{Guid.NewGuid():N}"[..20].ToUpperInvariant() : null;
        // Callback шлюзу → білінг (той самий шлях, що й POST /api/payments/callback).
        var result = await payments.HandleGatewayResultAsync(new GatewayResult(Attempt.Id, ok, providerTx, Invoice!.Amount, error));
        if (result == CallbackOutcome.Applied && TempData is not null) TempData["gw-tx"] = providerTx;
        return Redirect($"/gateway/checkout/{AttemptId}?sig={Sig}");
    }

    /// <summary>Повторна доставка того самого callback — перевірка ідемпотентності (BILL-17).</summary>
    public async Task<IActionResult> OnPostReplayAsync()
    {
        if (!await LoadAsync() || !Success) return Page();
        var result = await payments.HandleGatewayResultAsync(new GatewayResult(Attempt!.Id, true, Attempt.ProviderTxId, Invoice!.Amount, null));
        Flash(result == CallbackOutcome.Duplicate ? T["gateway.replayed"] : result.ToString(), "info");
        return Redirect($"/gateway/checkout/{AttemptId}?sig={Sig}");
    }
}
