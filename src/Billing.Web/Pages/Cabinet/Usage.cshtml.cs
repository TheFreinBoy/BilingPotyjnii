using Billing.Core.Billing;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Пакети послуг, місячний ліміт трафіку та історія споживання (US18, US19, Spec #16–17).</summary>
public class UsageModel(BillingService billing) : AppPage
{
    public List<ServicePackage> Packages { get; private set; } = [];
    public LimitInfo Limit { get; private set; } = null!;
    public List<UsageRecord> History { get; private set; } = [];
    [BindProperty] public int LimitMb { get; set; }

    private async Task LoadAsync()
    {
        Packages = await billing.ActivePackagesAsync(UserId);
        Limit = await billing.GetLimitAsync(UserId);
        History = await billing.UsageHistoryAsync(UserId, 30);
        if (LimitMb == 0) LimitMb = Limit.LimitMb;
    }

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostLimitAsync() => Run(async () =>
    {
        await billing.SetLimitAsync(UserId, LimitMb, Actor);
        Flash(LimitMb == 0 ? T["cabinet.usage.limitOff"] : T["cabinet.usage.limitSet", Fmt.Data(LimitMb)]);
        return RedirectToPage();
    }, LoadAsync);
}
