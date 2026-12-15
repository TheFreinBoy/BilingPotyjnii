using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Tariffs;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>
/// Добовий ліміт трафіку, push-сповіщення за налаштуваннями абонента, передплата/контракт з кредитним
/// лімітом, каталог за типом розрахунків і звіт «Доходи за регіонами».
/// </summary>
public sealed class BillingExtensionsTests : IDisposable
{
    private readonly TestDb _t = new();
    private const string Phone = "+380671112233";

    public void Dispose() => _t.Dispose();

    private Task<UsageResponse> UseDataAsync(int mb) => _t.Billing.RateUsageAsync(new UsageRequest(Phone, UsageKind.Data, mb));

    private async Task<User> ArrangeWithDailyLimitAsync(int dailyMb, int monthlyMb = 0)
    {
        var user = await _t.AddUserAsync(Phone, balance: 100);
        await _t.AddPackageAsync(user, 50_000, 90);
        await _t.Billing.SetLimitsAsync(user.Id, monthlyMb, dailyMb, Actor.System());
        _t.Sender.Invocations.Clear();
        return user;
    }

    // ---------- Добовий ліміт ----------

    [Fact]
    public async Task RateUsage_OverDailyLimit_DeniedAndAudited()
    {
        // Arrange
        await ArrangeWithDailyLimitAsync(dailyMb: 500);
        await UseDataAsync(450);

        // Act
        var denied = await UseDataAsync(100);

        // Assert
        Assert.False(denied.Allowed);
        Assert.Equal(ErrorCodes.LimitExceeded, denied.Code);
        Assert.Equal(LimitStatus.Exceeded, denied.LimitStatus);
        Assert.True(await _t.Db.Audit.AnyAsync(a => a.Action == AuditActions.LimitExceeded && a.Details.Contains("доба")));
    }

    [Fact]
    public async Task RateUsage_DailyLimit_ResetsNextDay()
    {
        // Arrange
        await ArrangeWithDailyLimitAsync(dailyMb: 500);
        await UseDataAsync(500);
        Assert.False((await UseDataAsync(1)).Allowed);

        // Act
        _t.Clock.Advance(TimeSpan.FromDays(1));
        var nextDay = await UseDataAsync(400);

        // Assert
        Assert.True(nextDay.Allowed);
    }

    [Fact]
    public async Task RateUsage_DailyWarning_SentOncePerDay()
    {
        // Arrange
        await ArrangeWithDailyLimitAsync(dailyMb: 1000);

        // Act
        await UseDataAsync(850);
        await UseDataAsync(50);

        // Assert
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms
            && m.Title == "Наближення до добового ліміту" && m.Body.Contains("85%")), It.IsAny<CancellationToken>()), Times.Once);

        _t.Clock.Advance(TimeSpan.FromDays(1));
        _t.Sender.Invocations.Clear();
        await UseDataAsync(900);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms
            && m.Title == "Наближення до добового ліміту"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RateUsage_MonthlyLimitStillApplies_WhenDailyIsSet()
    {
        // Arrange: добовий 800, місячний 1000 — на другий день місячний вичерпується раніше.
        await ArrangeWithDailyLimitAsync(dailyMb: 800, monthlyMb: 1000);
        await UseDataAsync(700);
        _t.Clock.Advance(TimeSpan.FromDays(1));

        // Act
        var r = await UseDataAsync(400);

        // Assert
        Assert.False(r.Allowed);
        var info = await _t.Billing.GetLimitAsync((await _t.Db.Users.SingleAsync()).Id);
        Assert.Equal(1000, info.LimitMb);
        Assert.Equal(800, info.DailyLimitMb);
        Assert.Equal(0, info.UsedTodayMb);
    }

    [Fact]
    public async Task SetLimits_DailyAboveMonthly_Rejected()
    {
        var user = await _t.AddUserAsync(Phone);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => _t.Billing.SetLimitsAsync(user.Id, 1000, 2000, Actor.System()));

        Assert.Equal(ErrorCodes.InvalidLimit, ex.Code);
    }

    [Fact]
    public async Task SetLimit_MonthlyOnly_KeepsDailyLimit()
    {
        var user = await _t.AddUserAsync(Phone);
        await _t.Billing.SetLimitsAsync(user.Id, 10_000, 700, Actor.System());

        await _t.Billing.SetLimitAsync(user.Id, 20_000, Actor.System());

        var info = await _t.Billing.GetLimitAsync(user.Id);
        Assert.Equal((20_000, 700), (info.LimitMb, info.DailyLimitMb));
    }

    // ---------- Push / SMS за налаштуваннями ----------

    private async Task<User> ArrangePrefsAsync(bool sms, bool push)
    {
        var user = await _t.AddUserAsync(Phone, balance: 100);
        await _t.Center.SetPreferencesAsync(user.Id, sms, push);
        return user;
    }

    [Fact]
    public async Task Notify_PushEnabled_SendsPushOnce()
    {
        var user = await ArrangePrefsAsync(sms: true, push: true);

        await _t.Notifications.NotifyAsync(user, NotificationTypes.TopUp, new Dictionary<string, object?> { ["amount"] = 50m, ["balance"] = 150m });

        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Push && m.UserId == user.Id),
            It.IsAny<CancellationToken>()), Times.Once);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Notify_PushDisabled_NoPushButInAppRecordKept()
    {
        var user = await ArrangePrefsAsync(sms: true, push: false);

        await _t.Notifications.NotifyAsync(user, NotificationTypes.TopUp, new Dictionary<string, object?> { ["amount"] = 50m, ["balance"] = 150m });
        await _t.Db.SaveChangesAsync();

        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Push), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(1, await _t.Center.UnreadCountAsync(user.Id));
    }

    [Fact]
    public async Task Notify_AllChannelsOff_OnlyInApp()
    {
        var user = await ArrangePrefsAsync(sms: false, push: false);

        await _t.Notifications.NotifyAsync(user, NotificationTypes.TopUp, new Dictionary<string, object?> { ["amount"] = 50m, ["balance"] = 150m });

        _t.Sender.Verify(s => s.SendAsync(It.IsAny<OutgoingMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PushFeed_ReturnsOnlyNewPushRecords()
    {
        // Arrange: push-журнал так, як його пише адаптер доставки.
        var user = await _t.AddUserAsync(Phone);
        var other = await _t.AddUserAsync("+380931112233");
        Notification Push(int uid, string title) => new()
            { UserId = uid, Channel = NotificationChannel.Push, Type = "outbox", Title = title, Body = "b", CreatedAt = _t.Now };
        _t.Db.Notifications.AddRange(Push(user.Id, "перше"), Push(other.Id, "чуже"));
        await _t.Db.SaveChangesAsync();
        var start = await _t.Center.PushFeedAsync(user.Id, null);
        _t.Db.Notifications.Add(Push(user.Id, "друге"));
        await _t.Db.SaveChangesAsync();

        // Act
        var next = await _t.Center.PushFeedAsync(user.Id, start.LastId);

        // Assert
        Assert.Empty(start.Items);
        Assert.Equal("друге", Assert.Single(next.Items).Title);
    }

    // ---------- Передплата / контракт ----------

    private async Task<User> PostpaidAsync(decimal balance, decimal credit)
    {
        var user = await _t.AddUserAsync(Phone, balance: balance);
        user.AccountType = AccountType.Postpaid;
        user.CreditLimit = credit;
        await _t.Db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task Charge_PostpaidWithinCredit_BalanceGoesNegative()
    {
        var user = await PostpaidAsync(balance: 50, credit: 300);

        await _t.Ledger.ChargeAsync(user, 200, "Тест");
        await _t.Db.SaveChangesAsync();

        Assert.Equal(-150m, user.Balance);
        Assert.Equal(150m, user.AvailableFunds);
    }

    [Fact]
    public async Task Charge_PostpaidBeyondCredit_Denied()
    {
        var user = await PostpaidAsync(balance: 50, credit: 300);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Ledger.ChargeAsync(user, 351, "Тест"));

        Assert.Equal(ErrorCodes.InsufficientFunds, ex.Code);
        Assert.Equal(50m, user.Balance);
    }

    [Fact]
    public async Task Charge_PrepaidIgnoresCreditLimit()
    {
        var user = await _t.AddUserAsync(Phone, balance: 50);
        user.CreditLimit = 300; // для передплати кредит не діє

        await Assert.ThrowsAsync<BillingException>(() => _t.Ledger.ChargeAsync(user, 60, "Тест"));

        Assert.Equal(50m, user.Balance);
    }

    [Fact]
    public async Task RateUsage_PostpaidOverage_UsesCredit()
    {
        // Arrange: пакетів немає, ціна 0.05 грн/МБ, 1000 МБ = 50 грн при балансі 10 і кредиті 100.
        var user = await PostpaidAsync(balance: 10, credit: 100);
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(user, tariff);

        // Act
        var r = await UseDataAsync(1000);

        // Assert
        Assert.True(r.Allowed);
        Assert.Equal(-40m, r.BalanceAfter);
    }

    [Fact]
    public async Task SetAccount_ChangesTypeCreditRegion_AndAudits()
    {
        var user = await _t.AddUserAsync(Phone, balance: 0);

        await _t.Admin.SetAccountAsync(user.Id, AccountType.Postpaid, 300, "Львівська", Actor.System("admin"));

        await using var fresh = _t.NewContext();
        var saved = await fresh.Users.SingleAsync(u => u.Id == user.Id);
        Assert.Equal((AccountType.Postpaid, 300m, "Львівська"), (saved.AccountType, saved.CreditLimit, saved.Region));
        Assert.True(await fresh.Audit.AnyAsync(a => a.Action == AuditActions.AccountChanged));
    }

    [Fact]
    public async Task SetAccount_ToPrepaidWithDebt_Rejected()
    {
        var user = await PostpaidAsync(balance: -100, credit: 300);

        await Assert.ThrowsAsync<BillingException>(() =>
            _t.Admin.SetAccountAsync(user.Id, AccountType.Prepaid, 0, null, Actor.System("admin")));
    }

    [Fact]
    public async Task SetRegion_Unknown_Rejected()
    {
        var user = await _t.AddUserAsync(Phone);

        await Assert.ThrowsAsync<ValidationException>(() => _t.Admin.SetRegionAsync(user.Id, "Атлантида", Actor.System()));
    }

    // ---------- Каталог за типом розрахунків ----------

    [Fact]
    public async Task Catalog_FiltersByAccountType()
    {
        // Arrange
        await _t.AddTariffAsync("Для всіх", 200);
        var contract = await _t.AddTariffAsync("Контракт", 390);
        contract.AccountType = AccountType.Postpaid;
        await _t.Db.SaveChangesAsync();
        var prepaid = await _t.AddUserAsync(Phone);
        var postpaid = await _t.AddUserAsync("+380931112233");
        postpaid.AccountType = AccountType.Postpaid;
        await _t.Db.SaveChangesAsync();

        // Act
        var forPrepaid = await _t.Tariffs.CatalogAsync(prepaid);
        var forPostpaid = await _t.Tariffs.CatalogAsync(postpaid);

        // Assert
        Assert.Equal(["Для всіх"], forPrepaid.Select(t => t.Name));
        Assert.Equal(["Для всіх", "Контракт"], forPostpaid.Select(t => t.Name));
    }

    [Fact]
    public async Task Connect_PostpaidOnlyTariffByPrepaid_Unavailable()
    {
        var contract = await _t.AddTariffAsync("Контракт", 390);
        contract.AccountType = AccountType.Postpaid;
        await _t.Db.SaveChangesAsync();
        var user = await _t.AddUserAsync(Phone, balance: 1000);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Tariffs.RequestConnectAsync(user.Id, contract.Id, "k1"));

        Assert.Equal(ErrorCodes.TariffUnavailable, ex.Code);
    }

    [Fact]
    public async Task Catalog_BudgetFilter_UpTo200()
    {
        await _t.AddTariffAsync("Дешевий", 160);
        await _t.AddTariffAsync("Межа", 200);
        await _t.AddTariffAsync("Дорогий", 320);

        var budget = await _t.Tariffs.CatalogAsync(SubscriberCategory.Standard, CatalogFilter.Budget);

        Assert.Equal(["Дешевий", "Межа"], budget.Select(t => t.Name));
    }

    // ---------- Звіт «Доходи за регіонами» ----------

    [Fact]
    public async Task RegionsReport_SumsNetRevenueSubscribersAndArpu()
    {
        // Arrange: Київ — двоє абонентів, 300 + 100 поповнень, 50 повернення; Львів — один, 200; один без регіону.
        var k1 = await _t.AddUserAsync("+380670000001");
        var k2 = await _t.AddUserAsync("+380670000002");
        var lviv = await _t.AddUserAsync("+380670000003");
        var none = await _t.AddUserAsync("+380670000004");
        (k1.Region, k2.Region, lviv.Region) = ("м. Київ", "м. Київ", "Львівська");
        FinancialTransaction Tx(User u, TransactionType type, decimal amount, PaymentChannel ch = PaymentChannel.Card) => new()
        {
            UserId = u.Id, Type = type, Channel = ch, Amount = amount, MoneyAmount = amount, Status = TransactionStatus.Completed,
            Description = "t", CreatedAt = _t.Now.AddDays(-1),
        };
        _t.Db.Transactions.AddRange(
            Tx(k1, TransactionType.TopUp, 300), Tx(k2, TransactionType.TopUp, 100), Tx(k1, TransactionType.Refund, 50),
            Tx(lviv, TransactionType.TopUp, 200, PaymentChannel.Crypto), Tx(lviv, TransactionType.TopUp, 999, PaymentChannel.Promo),
            Tx(none, TransactionType.Charge, 70));
        await _t.Db.SaveChangesAsync();

        // Act
        var report = await _t.Admin.BuildReportAsync(ReportType.Regions, _t.Now.AddDays(-7), _t.Now.AddDays(1));

        // Assert
        var rows = report.Rows.ToDictionary(r => (string)r[0]!, r => r.Skip(1).Select(v => Convert.ToDecimal(v)).ToArray());
        // Абонентів, поповнення, повернення, чистий дохід, ARPU, з них криптовалюта (промокоди й списання — не дохід).
        Assert.Equal([2m, 400m, 50m, 350m, 175m, 0m], rows["м. Київ"]);
        Assert.Equal([1m, 200m, 0m, 200m, 200m, 200m], rows["Львівська"]);
        Assert.Equal([1m, 0m, 0m, 0m, 0m, 0m], rows["Не вказано"]);
        Assert.Equal("м. Київ", report.Rows[0][0]);
    }
}
