using Billing.Core.Billing;
using Billing.Web.Infrastructure;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Головний екран кабінету (FR 2.1.4, US2): тариф, баланс, залишки, ліміт.</summary>
public class IndexModel(BillingService billing, SpendingService spending) : AppPage
{
    public IReadOnlyList<MonthlySpending> Spending { get; private set; } = [];
    public SubscriberOverview O { get; private set; } = null!;
    public int DataTotal { get; private set; }
    public int MinutesTotal { get; private set; }
    public int SmsTotal { get; private set; }

    public async Task OnGetAsync()
    {
        O = await billing.OverviewAsync(UserId);
        Spending = await spending.MonthlyAsync(UserId, 12);
        DataTotal = O.Packages.Where(p => p.Kind == PackageKind.Data).Sum(p => p.Total);
        MinutesTotal = O.Packages.Where(p => p.Kind == PackageKind.Voice).Sum(p => p.Total);
        SmsTotal = O.Packages.Where(p => p.Kind == PackageKind.Sms).Sum(p => p.Total);
    }

    public static string RingClass(int remaining, int total) =>
        total <= 0 || remaining <= 0 ? "ring danger" : remaining * 100 / total < 20 ? "ring warn" : "ring";

    public static string MeterClass(int remaining, int total) =>
        total <= 0 || remaining <= 0 ? "meter danger" : remaining * 100 / total < 20 ? "meter warn" : "meter";
}
