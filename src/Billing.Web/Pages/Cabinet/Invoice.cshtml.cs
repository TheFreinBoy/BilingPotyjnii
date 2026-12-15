using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Payments;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Інвойс: оплата з балансу/бонусів (Split Billing), через шлюз, повторна спроба (FR 2.4.1, 2.4.7, Spec #11–12).</summary>
public class InvoiceModel(PaymentService payments, LedgerService ledger, ProfileService profiles, CryptoPaymentService crypto) : AppPage
{
    public static readonly PaymentChannel[] GatewayChannels = PaymentService.GatewayChannels;

    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    public Invoice Invoice { get; private set; } = null!;
    public List<PaymentAttempt> Attempts { get; private set; } = [];
    public SplitResult? Split { get; private set; }
    public User Me { get; private set; } = null!;
    public CryptoInvoice? Crypto { get; private set; }
    public PaymentAttempt? LastAttempt => Attempts.FirstOrDefault();

    private async Task LoadAsync()
    {
        Invoice = await payments.GetInvoiceAsync(Id, UserId);
        Attempts = await payments.AttemptsAsync(Id);
        Me = await profiles.GetAsync(UserId);
        Crypto = await crypto.ForInvoiceAsync(Id, UserId);
        if (Invoice.Status == InvoiceStatus.Pending && Invoice.Purpose != InvoicePurpose.TopUp)
            Split = await ledger.PreviewAsync(Me, Invoice.Amount);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        try { await LoadAsync(); }
        catch (Billing.Core.Common.NotFoundException) { return NotFound(); }
        return Page();
    }

    public Task<IActionResult> OnPostBalanceAsync() => Run(async () =>
    {
        await payments.PayFromBalanceAsync(Id, UserId);
        Flash(T["cabinet.invoice.paidFromBalance"]);
        return RedirectToPage(new { id = Id });
    }, LoadAsync);

    public Task<IActionResult> OnPostGatewayAsync(PaymentChannel channel) => Run(async () =>
    {
        var session = await payments.StartGatewayPaymentAsync(Id, UserId, channel);
        return Redirect(session.RedirectUrl);
    }, LoadAsync);

    public Task<IActionResult> OnPostCancelAsync() => Run(async () =>
    {
        await payments.CancelInvoiceAsync(Id, UserId);
        Flash(T["cabinet.invoice.cancelled"], "info");
        return RedirectToPage(new { id = Id });
    }, LoadAsync);

    public string StatusBadge => Invoice.Status switch
    {
        InvoiceStatus.Paid => "badge-success",
        InvoiceStatus.Cancelled => "badge-muted",
        _ => "badge-warning",
    };
}
