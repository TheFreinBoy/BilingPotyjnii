using Billing.Core.Payments;
using Billing.Web.Infrastructure;

namespace Billing.Web.Pages;

/// <summary>Публічна квитанція за довгим невгадуваним токеном (NFR-S-4). Не містить персональних даних.</summary>
public class ReceiptModel(PaymentService payments) : AppPage
{
    public Invoice? Invoice { get; private set; }
    public async Task OnGetAsync(string token) => Invoice = await payments.GetInvoiceByTokenAsync(token ?? "");
}
