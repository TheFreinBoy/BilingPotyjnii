using Billing.Core.Tariffs;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Управління тарифами (FR 1.1.1–1.1.3, Spec #20).</summary>
public class TariffsModel(TariffService tariffs) : AppPage
{
    public List<Tariff> Tariffs { get; private set; } = [];
    public Dictionary<int, int> Counts { get; private set; } = [];

    private async Task LoadAsync()
    {
        Tariffs = await tariffs.ListAllAsync();
        Counts = await tariffs.ActiveSubscriptionCountsAsync();
    }

    public Task OnGetAsync() => LoadAsync();

    public Task<IActionResult> OnPostToggleAsync(int id, bool active) => Run(async () =>
    {
        await tariffs.SetActiveAsync(id, active, Actor);
        Flash(active ? T["admin.tariffs.activated"] : T["admin.tariffs.deactivated"]);
        return RedirectToPage();
    }, LoadAsync);
}
