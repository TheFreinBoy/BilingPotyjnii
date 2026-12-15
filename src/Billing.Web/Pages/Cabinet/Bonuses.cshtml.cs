using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Бонусний баланс, строки дії, історія та обмін балів на пакети (FR 2.6.1–2.6.3, US8, Spec #14–15).</summary>
public class BonusesModel(BonusService bonuses, IBillingDb db) : AppPage
{
    public BonusSummary Summary { get; private set; } = null!;
    public List<BonusExchangeOffer> Offers { get; private set; } = [];

    private async Task LoadAsync()
    {
        Summary = await bonuses.GetSummaryAsync(UserId);
        Offers = await db.BonusExchangeOffers.Where(o => o.IsActive).OrderBy(o => o.CostPoints).ToListAsync();
    }

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostExchangeAsync(int offerId) => Run(async () =>
    {
        var package = await bonuses.ExchangeAsync(UserId, offerId);
        Flash(T["cabinet.bonus.exchanged", package.Name]);
        return RedirectToPage();
    }, LoadAsync);
}
