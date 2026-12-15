using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Payments;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Баланс, поповнення (картка, гаманці, термінал, промокод), докупка пакетів, історія операцій (Spec #10, US3).</summary>
public class BalanceModel(PaymentService payments, BillingService billing, ProfileService profiles, CryptoPaymentService crypto) : AppPage
{
    public static readonly PaymentChannel[] TopUpChannels =
        [PaymentChannel.Card, PaymentChannel.GooglePay, PaymentChannel.ApplePay, PaymentChannel.Crypto, PaymentChannel.Terminal];

    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }

    [BindProperty] public string? Amount { get; set; }
    [BindProperty] public PaymentChannel Channel { get; set; } = PaymentChannel.Card;
    [BindProperty] public string IdemKey { get; set; } = "";
    [BindProperty] public string? PromoCode { get; set; }
    [BindProperty] public CryptoAsset Asset { get; set; } = CryptoAsset.USDT;
    public IReadOnlyDictionary<CryptoAsset, decimal> CryptoRates { get; private set; } = new Dictionary<CryptoAsset, decimal>();

    public User Me { get; private set; } = null!;
    public decimal Bonus { get; private set; }
    public List<Invoice> Pending { get; private set; } = [];
    public List<FinancialTransaction> Transactions { get; private set; } = [];
    public List<AddonOffer> Addons { get; private set; } = [];

    private async Task LoadAsync()
    {
        Me = await profiles.GetAsync(UserId);
        Bonus = (await billing.OverviewAsync(UserId)).BonusBalance;
        Pending = (await payments.InvoicesAsync(UserId)).Where(i => i.Status == InvoiceStatus.Pending).ToList();
        DateTime? from = From is null ? null : DateTime.SpecifyKind(From.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        DateTime? to = To is null ? null : DateTime.SpecifyKind(To.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        Transactions = await payments.TransactionsAsync(UserId, from, to);
        Addons = await billing.AddonOffersAsync();
        CryptoRates = await crypto.RatesAsync();
        if (string.IsNullOrEmpty(IdemKey)) IdemKey = NewIdemKey();
    }

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostTopUpAsync() => Run(async () =>
    {
        var amount = Money.Parse(Amount);
        if (Channel == PaymentChannel.Crypto)
        {
            // Симульований крипто-провайдер: курс фіксується на 15 хв, рахунок зараховується в гривні.
            var c = await crypto.CreateAsync(UserId, amount, Asset, IdemKey);
            return Redirect($"/gateway/crypto/{c.Id}");
        }
        var invoice = await payments.CreateTopUpInvoiceAsync(UserId, amount, Channel, IdemKey);
        if (invoice.Status != InvoiceStatus.Pending || Channel == PaymentChannel.Terminal)
            return Redirect($"/Cabinet/Invoice?id={invoice.Id}");
        var session = await payments.StartGatewayPaymentAsync(invoice.Id, UserId, Channel);
        return Redirect(session.RedirectUrl);
    }, LoadAsync);

    public Task<IActionResult> OnPostPromoAsync() => Run(async () =>
    {
        var tx = await payments.RedeemPromoAsync(UserId, PromoCode ?? "");
        Flash(T["cabinet.balance.promoDone", Fmt.Money(tx.Amount)]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostAddonAsync(int offerId) => Run(async () =>
    {
        var (package, tx) = await billing.PurchaseAddonAsync(UserId, offerId);
        Flash(T["cabinet.balance.addonDone", package.Name, Fmt.Points(tx.BonusAmount), Fmt.Money(tx.MoneyAmount)]);
        return RedirectToPage();
    }, LoadAsync);

    /// <summary>Швидкі періоди для історії операцій: ключ i18n і кількість днів (null — увесь час).</summary>
    public static readonly (string Key, int? Days)[] Presets =
        [("pay.period.7d", 7), ("pay.period.30d", 30), ("pay.period.3m", 90), ("pay.period.all", null)];

    public static DateOnly Today => DateOnly.FromDateTime(Fmt.Local(DateTime.UtcNow));

    /// <summary>Посилання на швидкий період (лише query-параметри, без JS).</summary>
    public static string PresetHref(int? days) =>
        days is null ? "/Cabinet/Balance#history" : $"/Cabinet/Balance?From={Today.AddDays(1 - days.Value):yyyy-MM-dd}&To={Today:yyyy-MM-dd}#history";

    /// <summary>Чи збігається поточний фільтр зі швидким періодом.</summary>
    public bool IsPreset(int? days) =>
        days is null ? From is null && To is null : From == Today.AddDays(1 - days.Value) && To == Today;

    public static string TxBadge(FinancialTransaction t) => t.Status == TransactionStatus.Refunded ? "badge-muted"
        : t.Type switch
        {
            TransactionType.TopUp => "badge-success",
            TransactionType.Refund => "badge-warning",
            TransactionType.Charge => "badge-info",
            _ => "badge-primary",
        };
}
