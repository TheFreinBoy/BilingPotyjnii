using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Tariffs;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Admin;

/// <summary>Правила пріоритетів тарифікації (Spec #21), вікові категорії (FR 1.2.1, 1.2.2), повноваження підтримки.</summary>
public class RulesModel(ChargingRulesService rules, SettingsService settings, BonusService bonuses, BillingDbContext db,
    Billing.Core.Payments.CryptoPaymentService crypto) : AppPage
{
    public List<ChargingRule> Rules { get; private set; } = [];
    [BindProperty] public List<RuleRow> Rows { get; set; } = [];
    [BindProperty] public int YouthMaxAge { get; set; }
    [BindProperty] public int SeniorMinAge { get; set; }
    [BindProperty] public string? RefundCap { get; set; }
    [BindProperty] public int DefaultLimitMb { get; set; }
    [BindProperty(SupportsGet = true)] public string? TestPhone { get; set; }
    [BindProperty(SupportsGet = true)] public string? TestAmount { get; set; }
    public TestResult? Test { get; private set; }
    public IReadOnlyDictionary<Billing.Core.Payments.CryptoAsset, decimal> CryptoRates { get; private set; } = new Dictionary<Billing.Core.Payments.CryptoAsset, decimal>();
    [BindProperty] public Dictionary<Billing.Core.Payments.CryptoAsset, string?> Rates { get; set; } = [];

    public sealed class RuleRow
    {
        public ChargingSource Source { get; set; }
        public int Priority { get; set; }
        public bool Enabled { get; set; }
    }

    public sealed record TestResult(string Phone, decimal Amount, decimal Bonus, decimal Balance, IReadOnlyList<ChargingSource> Order, SplitResult Split);

    private async Task LoadAsync()
    {
        Rules = await rules.ListAsync();
        Rows = Rules.Select(r => new RuleRow { Source = r.Source, Priority = r.Priority, Enabled = r.Enabled }).ToList();
        YouthMaxAge = await settings.GetIntAsync(SettingKeys.YouthMaxAge);
        SeniorMinAge = await settings.GetIntAsync(SettingKeys.SeniorMinAge);
        RefundCap = StaffInput.Str(await settings.GetDecimalAsync(SettingKeys.SupportRefundCap));
        DefaultLimitMb = await settings.GetIntAsync(SettingKeys.DefaultMonthlyLimitMb);
        CryptoRates = await crypto.RatesAsync();
    }

    /// <summary>Демо-курси симульованого крипто-провайдера (грн за 1 одиницю), з аудитом.</summary>
    public Task<IActionResult> OnPostCryptoAsync() => Run(async () =>
    {
        var current = await crypto.RatesAsync();
        foreach (var (asset, raw) in Rates)
        {
            var rate = StaffInput.Dec(raw, asset.ToString());
            if (current.GetValueOrDefault(asset) != rate) await crypto.SetRateAsync(asset, rate, Actor);
        }
        Flash(T["crypto.admin.saved"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnGetAsync() => Run(async () =>
    {
        await LoadAsync();
        if (!string.IsNullOrWhiteSpace(TestPhone))
        {
            var phone = PhoneNumber.Normalize(TestPhone);
            var amount = Billing.Core.Common.Money.ValidateAmount(StaffInput.Dec(TestAmount, T["col.amount"]));
            var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone && u.Role == UserRole.Subscriber)
                       ?? throw new Billing.Core.Common.NotFoundException(Billing.Core.Common.ErrorCodes.UserNotFound, "Абонента не знайдено.");
            var bonus = await bonuses.AvailableAsync(user.Id);
            var order = await rules.GetOrderAsync();
            // Лише попередній розрахунок — нічого не списується.
            Test = new TestResult(phone, amount, bonus, user.Balance, order, SplitBilling.Split(amount, bonus, user.AvailableFunds, order));
        }
        return Page();
    });

    public Task<IActionResult> OnPostRulesAsync() => Run(async () =>
    {
        await rules.UpdateAsync(Rows.Select(r => new ChargingRuleInput(r.Source, r.Priority, r.Enabled)).ToList(), Actor);
        Flash(T["admin.rules.saved"]);
        return RedirectToPage();
    }, async () => { var posted = Rows; await LoadAsync(); Rows = posted; });

    public Task<IActionResult> OnPostCategoriesAsync() => Run(async () =>
    {
        await settings.SetCategoryThresholdsAsync(YouthMaxAge, SeniorMinAge, Actor);
        Flash(T["admin.rules.categoriesSaved"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostSettingsAsync() => Run(async () =>
    {
        var cap = StaffInput.Dec(RefundCap, T["admin.rules.refundCap"]);
        if (cap < 0 || DefaultLimitMb < 0)
            throw new Billing.Core.Common.ValidationException(Billing.Core.Common.ErrorCodes.InvalidSettings, "Значення не можуть бути від'ємними.");
        await settings.SetAsync(SettingKeys.SupportRefundCap, StaffInput.Str(cap), Actor);
        await settings.SetAsync(SettingKeys.DefaultMonthlyLimitMb, DefaultLimitMb.ToString(System.Globalization.CultureInfo.InvariantCulture), Actor);
        Flash(T["admin.rules.settingsSaved"]);
        return RedirectToPage();
    }, LoadAsync);
}
