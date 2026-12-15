using System.Security.Cryptography;
using System.Text;
using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Gateway;

/// <summary>
/// Перехід на сторінку оплати LiqPay: форма з data/signature, що відправляється автоматично
/// (wwwroot/js/liqpay.js, без inline-скриптів). CSP form-action розширюється до https://www.liqpay.ua
/// лише тут і лише коли LiqPay увімкнено.
/// </summary>
public class LiqPayModel(BillingDbContext db, LiqPayGateway gateway, LiqPayState state) : AppPage
{
    [FromRoute] public int AttemptId { get; set; }
    [BindProperty(SupportsGet = true, Name = "t")] public string? Token { get; set; }
    public Invoice? Invoice { get; private set; }
    public string Data { get; private set; } = "";
    public string Signature { get; private set; } = "";
    public bool Sandbox => state.Sandbox;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!state.Enabled) return NotFound();
        var attempt = await db.PaymentAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == AttemptId);
        if (attempt is null) return NotFound();
        var invoice = await db.Invoices.AsNoTracking().FirstAsync(i => i.Id == attempt.InvoiceId);
        if (!TokenMatches(gateway.Token(attempt.Id, invoice.IdemKey), Token)) return NotFound();
        if (attempt.Status != AttemptStatus.Pending || invoice.Status != InvoiceStatus.Pending)
            return Redirect($"/gateway/liqpayresult/{attempt.Id}?t={Token}");
        Invoice = invoice;
        (Data, Signature) = gateway.BuildCheckoutForm(attempt, invoice, Text.Culture, $"{Request.Scheme}://{Request.Host}");
        Response.Headers.ContentSecurityPolicy =
            $"default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; frame-ancestors 'none'; form-action 'self' {LiqPayProtocol.Origin}";
        return Page();
    }

    public static bool TokenMatches(string expected, string? actual) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual ?? ""));
}
