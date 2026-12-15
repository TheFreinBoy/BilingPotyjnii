using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Recommendations;
using Billing.Core.Support;
using Billing.Infrastructure;
using Billing.Infrastructure.Data;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>Докупка пакетів, коригування балансу, картка абонента, рекомендації «кращий тариф», композиція DI.</summary>
public sealed class AdditionalScenarioTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Actor _admin = new(999, "admin", UserRole.Admin);

    public void Dispose() => _t.Dispose();

    private async Task<AddonOffer> AddOfferAsync(decimal price = 50m)
    {
        var offer = new AddonOffer { Name = "+5 ГБ", Kind = PackageKind.Data, Amount = 5120, Price = price, ValidDays = 30 };
        _t.Db.AddonOffers.Add(offer);
        await _t.Db.SaveChangesAsync();
        return offer;
    }

    // ---------- US17 · BILL-30: докупка пакета ----------

    [Fact]
    public async Task PurchaseAddon_EnoughFunds_PackageCreatedAndCharged()
    {
        var user = await _t.AddUserAsync(balance: 60);
        var offer = await AddOfferAsync(50m);

        var (package, tx) = await _t.Billing.PurchaseAddonAsync(user.Id, offer.Id);

        Assert.Equal(5120, package.Remaining);
        Assert.Equal(PackageSource.Addon, package.Source);
        Assert.Equal(50m, tx.MoneyAmount);
        await using var fresh = _t.NewContext();
        Assert.Equal(10m, (await fresh.Users.SingleAsync()).Balance);
    }

    [Fact]
    public async Task PurchaseAddon_NotEnough_ChargeFailedNotificationAndNoPackage()
    {
        var user = await _t.AddUserAsync(balance: 10);
        var offer = await AddOfferAsync(50m);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Billing.PurchaseAddonAsync(user.Id, offer.Id));

        Assert.Equal(ErrorCodes.InsufficientFunds, ex.Code);
        Assert.False(await _t.NewContext().Packages.AnyAsync());
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms && m.Recipient == user.Phone), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurchaseAddon_UnknownOffer_NotFound()
    {
        var user = await _t.AddUserAsync();

        await Assert.ThrowsAsync<NotFoundException>(() => _t.Billing.PurchaseAddonAsync(user.Id, 404));
    }

    // ---------- US26 · BILL-39: ручне коригування балансу ----------

    [Fact]
    public async Task AdjustBalance_Admin_BalanceChangedAndAudited()
    {
        var user = await _t.AddUserAsync(balance: 100);

        var tx = await _t.Payments.AdjustBalanceAsync(user.Id, -25.5m, "компенсація помилки", _admin);

        Assert.Equal(74.5m, tx.BalanceAfter);
        Assert.Equal(TransactionType.Adjustment, tx.Type);
        Assert.True(await _t.NewContext().Audit.AnyAsync(a => a.Details!.Contains("компенсація помилки")));
    }

    [Theory]
    [InlineData("0", "причина")]
    [InlineData("1.001", "причина")]
    [InlineData("10", " ")]
    public async Task AdjustBalance_InvalidInput_Rejected(string delta, string reason)
    {
        var user = await _t.AddUserAsync();

        await Assert.ThrowsAsync<ValidationException>(() =>
            _t.Payments.AdjustBalanceAsync(user.Id, decimal.Parse(delta, System.Globalization.CultureInfo.InvariantCulture), reason, _admin));
    }

    [Fact]
    public async Task AdjustBalance_Support_Forbidden()
    {
        var user = await _t.AddUserAsync();

        await Assert.ThrowsAsync<BillingException>(() =>
            _t.Payments.AdjustBalanceAsync(user.Id, 10, "x", new Actor(2, "support", UserRole.Support)));
    }

    // ---------- US21 · BILL-34: картка абонента для підтримки ----------

    [Fact]
    public async Task SupportCard_ShowsBalanceTariffAndRecentEvents()
    {
        var user = await _t.AddUserAsync(balance: 140);
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(user, tariff);
        await _t.AddPackageAsync(user, 1000, 10);
        await _t.Billing.RateUsageAsync(new UsageRequest(user.Phone, UsageKind.Data, 100));
        var support = await _t.AddUserAsync("+380500000002", role: UserRole.Support);

        var card = await _t.Support.GetCardAsync(user.Id, Actor.Of(support));

        Assert.Equal(140m, card.Balance);
        Assert.Equal(tariff.Name, card.TariffName);
        Assert.Equal(user.Phone, card.Phone);
    }

    [Fact]
    public async Task SupportCard_StaffUserId_NotFound()
    {
        var staff = await _t.AddUserAsync("+380500000002", role: UserRole.Support);

        await Assert.ThrowsAsync<NotFoundException>(() => _t.Support.GetCardAsync(staff.Id, Actor.Of(staff)));
    }

    // ---------- US20 · BILL-33: сповіщення про вигідніший тариф ----------

    [Fact]
    public async Task BetterTariffNotifications_CheaperAlternative_SentOncePer30Days()
    {
        var user = await _t.AddUserAsync(balance: 100);
        var expensive = await _t.AddTariffAsync("Дорогий", 400m);
        await _t.AddTariffAsync("Дешевий", 100m);
        await _t.AddActiveSubscriptionAsync(user, expensive);

        var first = await _t.Recommendations.SendBetterTariffNotificationsAsync();
        var second = await _t.Recommendations.SendBetterTariffNotificationsAsync();

        Assert.Equal(1, first);
        Assert.Equal(0, second);
        Assert.True(await _t.NewContext().Notifications.AnyAsync(n => n.Type == NotificationTypes.BetterTariff && n.Body.Contains("Дешевий")));
    }

    [Fact]
    public async Task BetterTariffNotifications_NoMeaningfulSaving_NotSent()
    {
        var user = await _t.AddUserAsync(balance: 100);
        var current = await _t.AddTariffAsync("Поточний", 100m);
        await _t.AddTariffAsync("Майже такий", 95m);
        await _t.AddActiveSubscriptionAsync(user, current);

        Assert.Equal(0, await _t.Recommendations.SendBetterTariffNotificationsAsync());
    }

    [Fact]
    public async Task UsageProfile_SumsLast30DaysByKind()
    {
        var user = await _t.AddUserAsync(balance: 100);
        await _t.AddPackageAsync(user, 5000, 40);
        await _t.AddPackageAsync(user, 500, 40, kind: PackageKind.Voice);
        await _t.Billing.RateUsageAsync(new UsageRequest(user.Phone, UsageKind.Data, 700));
        await _t.Billing.RateUsageAsync(new UsageRequest(user.Phone, UsageKind.Voice, 30));
        _t.Clock.Advance(TimeSpan.FromDays(31));
        await _t.Billing.RateUsageAsync(new UsageRequest(user.Phone, UsageKind.Data, 100));

        var profile = await _t.Recommendations.ProfileAsync(user.Id);

        Assert.Equal(100, profile.DataMb);
        Assert.Equal(0, profile.Minutes);
    }

    // ---------- Композиція залежностей (DependencyInjection.AddBilling) ----------

    [Fact]
    public async Task AddBilling_ResolvesEveryServiceAndAppWorksEndToEnd()
    {
        var name = $"file:di-{Guid.NewGuid():N}?mode=memory&cache=shared";
        await using var keepAlive = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={name}");
        await keepAlive.OpenAsync();
        var services = new ServiceCollection().AddLogging();
        services.AddBilling($"Data Source={name}");
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        await DbSeeder.SeedAsync(sp.GetRequiredService<BillingDbContext>(), sp.GetRequiredService<TimeProvider>());
        var overview = await sp.GetRequiredService<BillingService>().OverviewAsync(
            (await sp.GetRequiredService<BillingDbContext>().Users.SingleAsync(u => u.Phone == DbSeeder.DemoPhone)).Id);

        Assert.Equal(450m, overview.User.Balance);
        foreach (var type in new[] { typeof(AuthService), typeof(PaymentService), typeof(SupportService), typeof(AdminService),
                     typeof(RecommendationService), typeof(NotificationCenter), typeof(ProfileService) })
            Assert.NotNull(sp.GetRequiredService(type));
    }
}
