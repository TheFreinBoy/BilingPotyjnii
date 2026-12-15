using Billing.Core.Accounts;
using Billing.Core.Tariffs;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Каталог тарифів з фільтром, підключення та зміна тарифу (Spec #6–8, US4, US5, US12).</summary>
public class TariffsModel(TariffService tariffs, ProfileService profiles) : AppPage
{
    [BindProperty(SupportsGet = true)] public CatalogFilter Filter { get; set; } = CatalogFilter.All;
    [BindProperty(SupportsGet = true)] public int? Highlight { get; set; }

    public User Me { get; private set; } = null!;
    public List<Tariff> Items { get; private set; } = [];
    public Subscription? Active { get; private set; }
    public Subscription? Scheduled { get; private set; }

    private async Task LoadAsync()
    {
        Me = await profiles.GetAsync(UserId);
        Items = await tariffs.CatalogAsync(Me.Category, Filter);
        Active = await tariffs.ActiveAsync(UserId);
        Scheduled = await tariffs.ScheduledAsync(UserId);
    }

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostConnectAsync(int tariffId, string idemKey, ChangeMode mode) => Run(async () =>
    {
        var result = await tariffs.RequestConnectAsync(UserId, tariffId, idemKey, mode);
        if (result.Scheduled)
        {
            Flash(T["cabinet.tariffs.scheduledDone", result.Subscription.TariffName, Fmt.Date(result.Subscription.StartAt)]);
            return RedirectToPage("/Cabinet/MyTariffs");
        }
        Flash(T["cabinet.tariffs.invoiceCreated", result.Invoice!.Number], "info");
        return Redirect($"/Cabinet/Invoice?id={result.Invoice!.Id}");
    }, LoadAsync);
}
