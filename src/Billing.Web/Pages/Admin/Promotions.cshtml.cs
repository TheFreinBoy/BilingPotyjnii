using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Payments;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Бонусні акції, промокоди, пропозиції обміну та докупки (Spec #13, #15).</summary>
public class PromotionsModel(AdminService admin) : AppPage
{
    public List<BonusPromotion> Promotions { get; private set; } = [];
    public List<PromoCode> Codes { get; private set; } = [];
    public List<BonusExchangeOffer> Exchange { get; private set; } = [];
    public List<AddonOffer> Addons { get; private set; } = [];

    [BindProperty] public string? PromoName { get; set; }
    [BindProperty] public string? MinTopUp { get; set; }
    [BindProperty] public string? Percent { get; set; }
    [BindProperty] public int ValidDays { get; set; } = 30;
    [BindProperty] public string? Code { get; set; }
    [BindProperty] public string? CodeAmount { get; set; }
    [BindProperty] public string? CodeBonus { get; set; }
    [BindProperty] public int MaxUses { get; set; } = 100;
    [BindProperty] public int CodeDays { get; set; } = 30;

    private async Task LoadAsync()
    {
        Promotions = await admin.PromotionsAsync();
        Codes = await admin.PromoCodesAsync();
        Exchange = await admin.ExchangeOffersAsync();
        Addons = await admin.AddonOffersAsync();
    }

    public Task OnGetAsync() => LoadAsync();

    public Task<IActionResult> OnPostPromotionAsync() => Run(async () =>
    {
        await admin.CreatePromotionAsync(PromoName ?? "", StaffInput.Dec(MinTopUp, T["admin.promo.minTopUp"]), StaffInput.Dec(Percent, "%"), ValidDays, Actor);
        Flash(T["admin.promo.created"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostTogglePromotionAsync(int id) => Run(async () =>
    {
        await admin.TogglePromotionAsync(id, Actor);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostCodeAsync() => Run(async () =>
    {
        var p = await admin.CreatePromoCodeAsync(Code ?? "", StaffInput.Dec(CodeAmount, T["col.amount"]), StaffInput.Dec(CodeBonus, T["admin.promo.bonus"]), MaxUses, CodeDays, Actor);
        Flash(T["admin.promo.codeCreated", p.Code]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostToggleCodeAsync(int id) => Run(async () =>
    {
        await admin.TogglePromoCodeAsync(id, Actor);
        return RedirectToPage();
    }, LoadAsync);
}
