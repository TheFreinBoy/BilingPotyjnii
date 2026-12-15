using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Gateway;

/// <summary>
/// result_url LiqPay: абонент повертається сюди після оплати (GET або POST з data/signature).
/// Якщо callback на server_url ще не надійшов (напр. сайт на localhost недосяжний для LiqPay),
/// статус перевіряється запитом action=status і проходить той самий ідемпотентний шлях.
/// </summary>
[IgnoreAntiforgeryToken]
public class LiqPayResultModel(BillingDbContext db, LiqPayGateway gateway, LiqPayCallbackProcessor processor) : AppPage
{
    [FromRoute] public int AttemptId { get; set; }
    [BindProperty(SupportsGet = true, Name = "t")] public string? Token { get; set; }
    public PaymentAttempt? Attempt { get; private set; }
    public Invoice? Invoice { get; private set; }

    public Task<IActionResult> OnGetAsync() => LoadAsync();

    /// <summary>LiqPay може повертати абонента POST-запитом з data/signature — обробляємо як callback.</summary>
    public async Task<IActionResult> OnPostAsync(string? data, string? signature)
    {
        if (!string.IsNullOrEmpty(data)) await processor.HandleCallbackAsync(data, signature);
        return await LoadAsync();
    }

    private async Task<IActionResult> LoadAsync()
    {
        var attempt = await db.PaymentAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == AttemptId);
        if (attempt is null) return NotFound();
        var invoice = await db.Invoices.AsNoTracking().FirstAsync(i => i.Id == attempt.InvoiceId);
        if (!LiqPayModel.TokenMatches(gateway.Token(attempt.Id, invoice.IdemKey), Token)) return NotFound();
        if (attempt.Status == AttemptStatus.Pending)
        {
            await processor.CheckStatusAsync(attempt, invoice);
            attempt = await db.PaymentAttempts.AsNoTracking().FirstAsync(a => a.Id == AttemptId);
            invoice = await db.Invoices.AsNoTracking().FirstAsync(i => i.Id == attempt.InvoiceId);
        }
        Attempt = attempt;
        Invoice = invoice;
        return Page();
    }
}
