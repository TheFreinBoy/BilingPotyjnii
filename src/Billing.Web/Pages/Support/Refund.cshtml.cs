using Billing.Core.Payments;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Support;

/// <summary>Повернення коштів з каскадним скасуванням бонусів (Spec #24, FR 1.4.1–1.4.4).</summary>
public class RefundModel(PaymentService payments, BillingDbContext db) : AppPage
{
    [BindProperty(SupportsGet = true)] public int TransactionId { get; set; }
    [BindProperty] public string? Reason { get; set; }
    public RefundPreview? Preview { get; private set; }
    public string? SubscriberPhone { get; private set; }

    private async Task LoadAsync()
    {
        Preview = await payments.PreviewRefundAsync(TransactionId);
        SubscriberPhone = await db.Users.Where(u => u.Id == Preview.Transaction.UserId).Select(u => u.Phone).FirstOrDefaultAsync();
    }

    public Task<IActionResult> OnGetAsync() => Run(async () => { await LoadAsync(); return Page(); });

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        var refund = await payments.RefundAsync(TransactionId, Reason ?? "", Actor);
        Flash(T["support.refund.done", Fmt.Money(refund.Amount), Fmt.Points(refund.BonusAmount)]);
        return Redirect($"/Support/Subscriber?id={refund.UserId}&tab=payments");
    }, async () => { try { await LoadAsync(); } catch (Billing.Core.Common.BillingException) { } });
}
