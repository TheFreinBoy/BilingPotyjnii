using Billing.Core.Billing;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Пакети послуг, місячний і добовий ліміти трафіку та історія споживання (US18, US19, Spec #16–17).</summary>
public class UsageModel(BillingService billing) : AppPage
{
    public List<ServicePackage> Packages { get; private set; } = [];
    public LimitInfo Limit { get; private set; } = null!;
    public List<UsageRecord> History { get; private set; } = [];
    [BindProperty] public int LimitMb { get; set; }
    [BindProperty] public int DailyLimitMb { get; set; }

    private async Task LoadAsync()
    {
        Packages = await billing.ActivePackagesAsync(UserId);
        Limit = await billing.GetLimitAsync(UserId);
        History = await billing.UsageHistoryAsync(UserId, 30);
        if (Request.Method == "GET") { LimitMb = Limit.LimitMb; DailyLimitMb = Limit.DailyLimitMb; }
    }

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostLimitAsync() => Run(async () =>
    {
        await billing.SetLimitsAsync(UserId, LimitMb, DailyLimitMb, Actor);
        Flash(LimitMb == 0 && DailyLimitMb == 0 ? T["cabinet.usage.limitOff"]
            : T["limit.saved", LimitMb == 0 ? "—" : Fmt.Data(LimitMb), DailyLimitMb == 0 ? "—" : Fmt.Data(DailyLimitMb)]);
        return RedirectToPage();
    }, LoadAsync);
}
