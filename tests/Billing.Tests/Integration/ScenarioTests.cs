using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>Наскрізні сценарії «бізнес-логіка → рівень зберігання → SQLite».</summary>
public sealed class ScenarioTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Actor _admin = new(999, "admin", UserRole.Admin);

    public void Dispose() => _t.Dispose();

    private async Task<decimal> BalanceAsync(int userId)
    {
        await using var fresh = _t.NewContext();
        return (await fresh.Users.SingleAsync(u => u.Id == userId)).Balance;
    }

    private async Task<(Invoice Invoice, int AttemptId)> StartCardTopUpAsync(int userId, decimal amount, string key = "topup-1")
    {
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(userId, amount, PaymentChannel.Card, key);
        await _t.Payments.StartGatewayPaymentAsync(invoice.Id, userId, PaymentChannel.Card);
        var attempt = await _t.Db.PaymentAttempts.Where(a => a.InvoiceId == invoice.Id).OrderByDescending(a => a.Id).FirstAsync();
        return (invoice, attempt.Id);
    }

    // ---------- US3 · BILL-6 / US15 · BILL-28 ----------

    [Fact]
    public async Task TopUpByCard_GatewaySuccess_BalanceIncreasedAndCashbackAccrued()
    {
        var user = await _t.AddUserAsync(balance: 40);
        await _t.AddPromotionAsync(minTopUp: 100, percent: 5);
        var (invoice, attemptId) = await StartCardTopUpAsync(user.Id, 100);

        var outcome = await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attemptId, true, "TX-1", 100m, null));

        Assert.Equal(CallbackOutcome.Applied, outcome);
        Assert.Equal(140m, await BalanceAsync(user.Id));
        Assert.Equal(5m, await _t.Bonuses.AvailableAsync(user.Id));
        Assert.Equal(InvoiceStatus.Paid, (await _t.NewContext().Invoices.SingleAsync(i => i.Id == invoice.Id)).Status);
    }

    [Fact]
    public async Task TopUpInvoice_SameIdemKey_ReturnsSameInvoice()
    {
        var user = await _t.AddUserAsync();

        var a = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 100, PaymentChannel.Card, "same");
        var b = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 100, PaymentChannel.Card, "same");

        Assert.Equal(a.Id, b.Id);
        Assert.Equal(1, await _t.Db.Invoices.CountAsync());
    }

    // ---------- BILL-17 (регресія) ----------

    [Fact]
    public async Task GatewayCallback_DeliveredTwice_BalanceIncreasedOnce()
    {
        var user = await _t.AddUserAsync(balance: 40);
        var (_, attemptId) = await StartCardTopUpAsync(user.Id, 100);
        var callback = new GatewayResult(attemptId, true, "TX-DUP", 100m, null);

        var first = await _t.Payments.HandleGatewayResultAsync(callback);
        var second = await _t.Payments.HandleGatewayResultAsync(callback);

        Assert.Equal(CallbackOutcome.Applied, first);
        Assert.Equal(CallbackOutcome.Duplicate, second);
        Assert.Equal(140m, await BalanceAsync(user.Id));
        Assert.Equal(1, await _t.NewContext().Transactions.CountAsync(t => t.ExternalId == "TX-DUP"));
    }

    // ---------- US13 · BILL-26 ----------

    [Fact]
    public async Task GatewayDecline_ThenRetry_SameInvoiceAndSingleSuccessfulTransaction()
    {
        var user = await _t.AddUserAsync(balance: 0);
        var (invoice, attempt1) = await StartCardTopUpAsync(user.Id, 100);

        var declined = await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attempt1, false, null, 100m, "Відмова банку"));
        await _t.Payments.StartGatewayPaymentAsync(invoice.Id, user.Id, PaymentChannel.Card);
        var attempt2 = await _t.Db.PaymentAttempts.MaxAsync(a => a.Id);
        var applied = await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attempt2, true, "TX-OK", 100m, null));

        Assert.Equal(CallbackOutcome.Declined, declined);
        Assert.Equal(CallbackOutcome.Applied, applied);
        Assert.Equal(100m, await BalanceAsync(user.Id));
        await using var fresh = _t.NewContext();
        Assert.Equal(1, await fresh.Transactions.CountAsync());
        Assert.Equal(2, await fresh.PaymentAttempts.CountAsync(a => a.InvoiceId == invoice.Id));
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms && m.Title == "Оплата неуспішна"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GatewayCallback_AmountMismatch_DeclinedAndCriticalEvent()
    {
        var user = await _t.AddUserAsync();
        var (_, attemptId) = await StartCardTopUpAsync(user.Id, 100);

        var outcome = await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attemptId, true, "TX-X", 1m, null));

        Assert.Equal(CallbackOutcome.Declined, outcome);
        Assert.Equal(0m, await BalanceAsync(user.Id));
        Assert.True(await _t.NewContext().MonitoringEvents.AnyAsync(e => e.Severity == Severity.Critical));
    }

    // ---------- US6 · BILL-9 ----------

    [Fact]
    public async Task Refund_BonusAlreadySpent_BlockedAndNothingChanged()
    {
        var user = await _t.AddUserAsync(balance: 500);
        await _t.AddPromotionAsync(minTopUp: 100, percent: 10);
        var (_, attemptId) = await StartCardTopUpAsync(user.Id, 200);
        await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attemptId, true, "TX-R", 200m, null));
        await _t.Bonuses.SpendAsync(user.Id, 5m, BonusMovementReason.Spend, "витрата", null);
        await _t.Db.SaveChangesAsync();
        var txId = (await _t.Db.Transactions.SingleAsync(t => t.ExternalId == "TX-R")).Id;

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Payments.RefundAsync(txId, "тест", _admin));

        Assert.Equal(ErrorCodes.RefundBlockedBonusSpent, ex.Code);
        Assert.Equal(700m, await BalanceAsync(user.Id));
        _t.Gateway.Verify(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Refund_SupportAboveCap_Rejected()
    {
        var user = await _t.AddUserAsync(balance: 1000);
        var (_, attemptId) = await StartCardTopUpAsync(user.Id, 600);
        await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attemptId, true, "TX-BIG", 600m, null));
        var txId = (await _t.Db.Transactions.SingleAsync()).Id;

        var ex = await Assert.ThrowsAsync<BillingException>(() =>
            _t.Payments.RefundAsync(txId, "", new Actor(5, "support", UserRole.Support)));

        Assert.Equal(ErrorCodes.RefundLimitExceeded, ex.Code);
    }

    // ---------- US12 · BILL-25 / US5 · BILL-8 / US17 · BILL-30 ----------

    [Fact]
    public async Task ConnectTariff_RepeatedClicks_SinglePendingInvoice()
    {
        var user = await _t.AddUserAsync();
        var tariff = await _t.AddTariffAsync();

        var first = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "k1");
        var sameKey = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "k1");
        var newKey = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "k2");

        Assert.Equal(first.Invoice!.Id, sameKey.Invoice!.Id);
        Assert.Equal(first.Invoice.Id, newKey.Invoice!.Id);
        Assert.True(newKey.Reused);
        Assert.Equal(1, await _t.Db.Invoices.CountAsync());
        Assert.Equal(InvoiceStatus.Pending, first.Invoice.Status);
    }

    [Fact]
    public async Task PayFromBalance_SplitBonusThenMoney_ActivatesTariffWithPackages()
    {
        var user = await _t.AddUserAsync(balance: 200);
        _t.Bonuses.Grant(user, BonusType.Promo, 20m, 30, "промо");
        await _t.Db.SaveChangesAsync();
        var tariff = await _t.AddTariffAsync(price: 150m);
        var r = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "k1");

        await _t.Payments.PayFromBalanceAsync(r.Invoice!.Id, user.Id);

        await using var fresh = _t.NewContext();
        var charge = await fresh.Transactions.SingleAsync(t => t.Type == TransactionType.Charge);
        Assert.Equal(20m, charge.BonusAmount);
        Assert.Equal(130m, charge.MoneyAmount);
        Assert.Equal(70m, await BalanceAsync(user.Id));
        Assert.Equal(SubscriptionStatus.Active, (await fresh.Subscriptions.SingleAsync()).Status);
        Assert.Equal(3, await fresh.Packages.CountAsync(p => p.UserId == user.Id));
    }

    [Fact]
    public async Task PayFromBalance_NotEnough_NothingChargedTariffNotActive()
    {
        var user = await _t.AddUserAsync(balance: 100);
        var tariff = await _t.AddTariffAsync(price: 150m);
        var r = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "k1");

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Payments.PayFromBalanceAsync(r.Invoice!.Id, user.Id));

        Assert.Equal(ErrorCodes.InsufficientFunds, ex.Code);
        Assert.Equal(100m, await BalanceAsync(user.Id));
        Assert.False(await _t.NewContext().Subscriptions.AnyAsync(s => s.Status == SubscriptionStatus.Active));
    }

    [Fact]
    public async Task ChangeTariff_Immediately_PreviousArchivedOnlyOneActive()
    {
        var user = await _t.AddUserAsync(balance: 1000);
        var oldTariff = await _t.AddTariffAsync("Старий", 100m);
        var newTariff = await _t.AddTariffAsync("Новий", 200m);
        await _t.AddActiveSubscriptionAsync(user, oldTariff);
        var r = await _t.Tariffs.RequestConnectAsync(user.Id, newTariff.Id, "k1");

        await _t.Payments.PayFromBalanceAsync(r.Invoice!.Id, user.Id);

        await using var fresh = _t.NewContext();
        var subs = await fresh.Subscriptions.ToListAsync();
        Assert.Single(subs, s => s.Status == SubscriptionStatus.Active);
        Assert.Equal(newTariff.Id, subs.Single(s => s.Status == SubscriptionStatus.Active).TariffId);
        Assert.Equal(SubscriptionStatus.Archived, subs.Single(s => s.TariffId == oldTariff.Id).Status);
    }

    [Fact]
    public async Task ConnectSameActiveTariff_Throws()
    {
        var user = await _t.AddUserAsync();
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(user, tariff);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "k"));

        Assert.Equal(ErrorCodes.TariffAlreadyActive, ex.Code);
    }

    [Fact]
    public async Task ConnectTariffForOtherCategory_Unavailable()
    {
        var user = await _t.AddUserAsync();
        var youth = await _t.AddTariffAsync("Молодіжний", category: SubscriberCategory.Youth);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Tariffs.RequestConnectAsync(user.Id, youth.Id, "k"));

        Assert.Equal(ErrorCodes.TariffUnavailable, ex.Code);
    }

    // ---------- US7 · BILL-10 ----------

    [Fact]
    public async Task PeriodEnd_AutoRenewWithFunds_ExtendedAndCharged()
    {
        var user = await _t.AddUserAsync(balance: 200);
        var tariff = await _t.AddTariffAsync(price: 150m);
        var sub = await _t.AddActiveSubscriptionAsync(user, tariff, daysLeft: 0);
        var oldEnd = sub.EndAt!.Value;
        _t.Clock.Advance(TimeSpan.FromMinutes(1));

        var result = await _t.Tariffs.RunPeriodEndAsync();

        Assert.Equal(1, result.Renewed);
        Assert.Equal(50m, await BalanceAsync(user.Id));
        var saved = await _t.NewContext().Subscriptions.SingleAsync();
        Assert.Equal(SubscriptionStatus.Active, saved.Status);
        Assert.Equal(oldEnd.AddDays(30), saved.EndAt);
    }

    [Fact]
    public async Task PeriodEnd_AutoRenewWithoutFunds_ArchivedAndNotified()
    {
        var user = await _t.AddUserAsync(balance: 10);
        var tariff = await _t.AddTariffAsync(price: 150m);
        await _t.AddActiveSubscriptionAsync(user, tariff, daysLeft: 0);
        _t.Clock.Advance(TimeSpan.FromMinutes(1));

        var result = await _t.Tariffs.RunPeriodEndAsync();

        Assert.Equal(1, result.Failed);
        Assert.Equal(10m, await BalanceAsync(user.Id));
        Assert.Equal(SubscriptionStatus.Archived, (await _t.NewContext().Subscriptions.SingleAsync()).Status);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms && m.Title == "Не вдалося продовжити тариф"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PeriodEnd_ScheduledSwitch_NewTariffActivated()
    {
        var user = await _t.AddUserAsync(balance: 500);
        var current = await _t.AddTariffAsync("Поточний", 100m);
        var next = await _t.AddTariffAsync("Наступний", 200m);
        await _t.AddActiveSubscriptionAsync(user, current, daysLeft: 1);
        var scheduled = await _t.Tariffs.RequestConnectAsync(user.Id, next.Id, "k", ChangeMode.NextPeriod);
        _t.Clock.Advance(TimeSpan.FromDays(2));

        var result = await _t.Tariffs.RunPeriodEndAsync();

        Assert.True(scheduled.Scheduled);
        Assert.Equal(1, result.Switched);
        Assert.Equal(next.Id, (await _t.NewContext().Subscriptions.SingleAsync(s => s.Status == SubscriptionStatus.Active)).TariffId);
        Assert.Equal(300m, await BalanceAsync(user.Id));
    }

    // ---------- US16 · BILL-29 / US14 · BILL-27 ----------

    [Fact]
    public async Task ExchangeBonuses_Enough_PackageCreatedAndPointsSpent()
    {
        var user = await _t.AddUserAsync();
        _t.Bonuses.Grant(user, BonusType.Promo, 150m, 30, "промо");
        var offer = new BonusExchangeOffer { Name = "1 ГБ", CostPoints = 100, PackageKind = PackageKind.Data, PackageAmount = 1024, IsActive = true };
        _t.Db.BonusExchangeOffers.Add(offer);
        await _t.Db.SaveChangesAsync();

        var package = await _t.Bonuses.ExchangeAsync(user.Id, offer.Id);

        Assert.Equal(1024, package.Remaining);
        Assert.Equal(PackageSource.Bonus, package.Source);
        Assert.Equal(50m, await _t.Bonuses.AvailableAsync(user.Id));
    }

    [Fact]
    public async Task ExchangeBonuses_NotEnough_RejectedAndNoPackage()
    {
        var user = await _t.AddUserAsync();
        _t.Bonuses.Grant(user, BonusType.Promo, 99.99m, 30, "промо");
        var offer = new BonusExchangeOffer { Name = "1 ГБ", CostPoints = 100, PackageKind = PackageKind.Data, PackageAmount = 1024, IsActive = true };
        _t.Db.BonusExchangeOffers.Add(offer);
        await _t.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Bonuses.ExchangeAsync(user.Id, offer.Id));

        Assert.Equal(ErrorCodes.InsufficientBonuses, ex.Code);
        Assert.False(await _t.NewContext().Packages.AnyAsync());
    }

    [Fact]
    public async Task RedeemPromo_SecondTime_Rejected()
    {
        var user = await _t.AddUserAsync();
        _t.Db.PromoCodes.Add(new PromoCode { Code = "WELCOME50", Amount = 50, BonusAmount = 20, MaxUses = 10, ExpiresAt = _t.Now.AddDays(5), IsActive = true });
        await _t.Db.SaveChangesAsync();

        await _t.Payments.RedeemPromoAsync(user.Id, "welcome50");
        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Payments.RedeemPromoAsync(user.Id, "WELCOME50"));

        Assert.Equal(ErrorCodes.PromoAlreadyUsed, ex.Code);
        Assert.Equal(50m, await BalanceAsync(user.Id));
        Assert.Equal(20m, await _t.Bonuses.AvailableAsync(user.Id));
    }

    [Fact]
    public async Task TerminalTopUp_ConfirmedTwice_CreditedOnce()
    {
        var user = await _t.AddUserAsync();
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 75m, PaymentChannel.Terminal, "term");

        var first = await _t.Payments.ConfirmTerminalAsync(invoice.TerminalCode!, 75m, "T-1");
        var second = await _t.Payments.ConfirmTerminalAsync(invoice.TerminalCode!, 75m, "T-1");

        Assert.Equal(CallbackOutcome.Applied, first);
        Assert.Equal(CallbackOutcome.Duplicate, second);
        Assert.Equal(75m, await BalanceAsync(user.Id));
    }

    // ---------- US18 · BILL-31 ----------

    [Fact]
    public async Task RateUsage_BonusPackageBeforeTariffPackage_ThenMoney()
    {
        var user = await _t.AddUserAsync(balance: 10);
        var tariff = await _t.AddTariffAsync(extraMbPrice: 0.05m);
        await _t.AddActiveSubscriptionAsync(user, tariff);
        var main = await _t.AddPackageAsync(user, 100, 20, PackageSource.Tariff);
        var bonus = await _t.AddPackageAsync(user, 50, 2, PackageSource.Bonus);

        var r = await _t.Billing.RateUsageAsync(new UsageRequest(user.Phone, UsageKind.Data, 200));

        Assert.True(r.Allowed);
        Assert.Equal([new PackageDeduction(bonus.Id, 50), new PackageDeduction(main.Id, 100)], r.Deductions);
        Assert.Equal(2.5m, r.MoneyCharged);
        Assert.Equal(7.5m, await BalanceAsync(user.Id));
        Assert.Equal(200, (await _t.NewContext().Usage.SingleAsync()).Amount);
    }

    // ---------- US22/US23 · BILL-35, BILL-36 ----------

    [Fact]
    public async Task Ticket_EscalateThenResolve_AdminAlertedSubscriberNotified()
    {
        var subscriber = await _t.AddUserAsync();
        var support = await _t.AddUserAsync("+380500000002", role: UserRole.Support);
        var admin = await _t.AddUserAsync("+380500000001", role: UserRole.Admin);
        var supportActor = Actor.Of(support);
        var ticket = await _t.Support.CreateTicketAsync(subscriber.Id, TicketType.Billing, "Подвійне списання", "Списали двічі за пакет", supportActor);
        _t.Sender.Invocations.Clear();

        await _t.Support.EscalateAsync(ticket.Id, "Потрібен рефанд", supportActor);
        await _t.Support.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved, "Кошти повернено", Actor.Of(admin));

        await using var fresh = _t.NewContext();
        var saved = await fresh.Tickets.SingleAsync();
        Assert.Equal(TicketStatus.Resolved, saved.Status);
        Assert.Equal(2, saved.Level);
        Assert.True(await fresh.Notifications.AnyAsync(n => n.UserId == admin.Id && n.Type == "ticket_escalated"));
        Assert.True(await fresh.Notifications.AnyAsync(n => n.UserId == subscriber.Id && n.Type == NotificationTypes.TicketResolved));
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms && m.Recipient == subscriber.Phone && m.Title == "Звернення вирішено"), It.IsAny<CancellationToken>()), Times.Once);
        Assert.True(await fresh.Audit.CountAsync(a => a.EntityType == "Ticket") >= 3);
    }

    [Fact]
    public async Task Ticket_SubscriberViewsOwnTicket_InternalCommentsHidden()
    {
        var subscriber = await _t.AddUserAsync();
        var support = await _t.AddUserAsync("+380500000002", role: UserRole.Support);
        var ticket = await _t.Support.CreateTicketAsync(subscriber.Id, TicketType.Other, "Питання", "Текст питання", Actor.Of(subscriber));
        await _t.Support.AddCommentAsync(ticket.Id, "внутрішня примітка", true, Actor.Of(support));
        await _t.Support.AddCommentAsync(ticket.Id, "відповідь абоненту", false, Actor.Of(support));
        _t.Db.ChangeTracker.Clear();

        var view = await _t.Support.GetAsync(ticket.Id, Actor.Of(subscriber));

        Assert.Equal(["відповідь абоненту"], view.Comments.Select(c => c.Text));
    }

    // ---------- US1 · BILL-4 / US10 · BILL-23 ----------

    [Fact]
    public async Task LoginWithCode_WrongCode_RejectedAndAttemptCounted()
    {
        var user = await _t.AddUserAsync();
        await _t.Auth.RequestCodeAsync(user.Phone, OtpPurpose.Login);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithCodeAsync(user.Phone, "000000"));

        Assert.Equal(ErrorCodes.InvalidCode, ex.Code);
        Assert.Equal(1, (await _t.NewContext().OtpCodes.SingleAsync()).FailedAttempts);
    }

    [Fact]
    public async Task LoginWithCode_CorrectThenReused_SecondUseRejected()
    {
        var user = await _t.AddUserAsync();
        await _t.Auth.RequestCodeAsync(user.Phone, OtpPurpose.Login);

        var logged = await _t.Auth.LoginWithCodeAsync(user.Phone, "123456");
        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithCodeAsync(user.Phone, "123456"));

        Assert.Equal(user.Id, logged.Id);
        Assert.Equal(ErrorCodes.InvalidCode, ex.Code);
    }

    [Fact]
    public async Task LoginWithCode_Expired_Rejected()
    {
        var user = await _t.AddUserAsync();
        await _t.Auth.RequestCodeAsync(user.Phone, OtpPurpose.Login);
        _t.Clock.Advance(AuthService.CodeTtl + TimeSpan.FromSeconds(1));

        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithCodeAsync(user.Phone, "123456"));
    }

    [Fact]
    public async Task LoginWithCode_AfterMaxAttempts_EvenCorrectCodeRejected()
    {
        var user = await _t.AddUserAsync();
        await _t.Auth.RequestCodeAsync(user.Phone, OtpPurpose.Login);
        for (var i = 0; i < AuthService.MaxAttempts; i++)
            await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithCodeAsync(user.Phone, "999999"));

        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithCodeAsync(user.Phone, "123456"));
    }

    [Fact]
    public async Task Register_ValidCode_UserCreatedWithCategoryAndHashedPassword()
    {
        _t.Db.Settings.AddRange(new SystemSetting { Key = SettingKeys.YouthMaxAge, Value = "25" }, new SystemSetting { Key = SettingKeys.SeniorMinAge, Value = "60" });
        await _t.Db.SaveChangesAsync();
        await _t.Auth.RequestCodeAsync("0931234567", OtpPurpose.Register);

        var user = await _t.Auth.RegisterAsync("0931234567", "123456", "Secret123", "Тарас", new DateOnly(2004, 9, 1));

        Assert.Equal("+380931234567", user.Phone);
        Assert.Equal(SubscriberCategory.Youth, user.Category);
        Assert.NotEqual("Secret123", user.PasswordHash);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Body.Contains("123456")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Register_ExistingPhone_Rejected()
    {
        var user = await _t.AddUserAsync();

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.RequestCodeAsync(user.Phone, OtpPurpose.Register));

        Assert.Equal(ErrorCodes.PhoneTaken, ex.Code);
    }

    [Fact]
    public async Task ResetPassword_ValidCode_OldPasswordStopsWorking()
    {
        var user = await _t.AddUserAsync();
        var stamp = user.SecurityStamp;
        await _t.Auth.RequestCodeAsync(user.Phone, OtpPurpose.ResetPassword);

        await _t.Auth.ResetPasswordAsync(user.Phone, "123456", "NewPass123");

        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithPasswordAsync(user.Phone, "Test12345"));
        var logged = await _t.Auth.LoginWithPasswordAsync(user.Phone, "NewPass123");
        Assert.NotEqual(stamp, logged.SecurityStamp);
    }

    // ---------- US24 · BILL-37 / US26 · BILL-39 ----------

    [Fact]
    public async Task AdminDashboard_AggregatesFromDatabase()
    {
        var user = await _t.AddUserAsync(balance: 0);
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(user, tariff);
        var (_, a1) = await StartCardTopUpAsync(user.Id, 100, "a");
        await _t.Payments.HandleGatewayResultAsync(new GatewayResult(a1, true, "D-1", 100m, null));
        var (_, a2) = await StartCardTopUpAsync(user.Id, 50, "b");
        await _t.Payments.HandleGatewayResultAsync(new GatewayResult(a2, false, null, 50m, "decline"));

        var d = await _t.Admin.DashboardAsync(_t.Now.AddDays(-1), _t.Now.AddDays(1));

        Assert.Equal(1, d.ActiveSubscribers);
        Assert.Equal(1, d.PaymentsSucceeded);
        Assert.Equal(1, d.PaymentsFailed);
        Assert.Equal(100m, d.Revenue);
        Assert.Equal(2, d.InvoicesToday);
    }

    [Fact]
    public async Task ChargingRules_UpdatedOrder_UsedByLedger()
    {
        var user = await _t.AddUserAsync(balance: 100);
        _t.Bonuses.Grant(user, BonusType.Promo, 100m, 30, "промо");
        await _t.Db.SaveChangesAsync();
        await _t.Rules.UpdateAsync(
        [
            new ChargingRuleInput(ChargingSource.MainBalance, 1, true),
            new ChargingRuleInput(ChargingSource.Bonus, 2, true),
            new ChargingRuleInput(ChargingSource.Package, 3, true),
        ], _admin);

        var tx = await _t.Ledger.ChargeAsync(user, 30m, "тест");

        Assert.Equal(30m, tx.MoneyAmount);
        Assert.Equal(0m, tx.BonusAmount);
        Assert.True(await _t.NewContext().Audit.AnyAsync(a => a.Action == "rules.charging_changed"));
    }

    [Fact]
    public async Task ChargingRules_DuplicateSource_Rejected()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _t.Rules.UpdateAsync(
        [
            new ChargingRuleInput(ChargingSource.MainBalance, 1, true),
            new ChargingRuleInput(ChargingSource.MainBalance, 2, true),
            new ChargingRuleInput(ChargingSource.Package, 3, true),
        ], _admin));
    }

    [Fact]
    public async Task Recommendations_ReturnExactlyThreeForCategory()
    {
        var user = await _t.AddUserAsync();
        for (var i = 1; i <= 5; i++) await _t.AddTariffAsync($"T{i}", 50m * i);
        await _t.AddTariffAsync("Молодіжний", 10m, category: SubscriberCategory.Youth);

        var list = await _t.Recommendations.RecommendAsync(user.Id, new Billing.Core.Recommendations.UsageProfile(1000, 100, 10, 0));

        Assert.Equal(3, list.Count);
        Assert.DoesNotContain(list, r => r.Tariff.Name == "Молодіжний");
        Assert.Equal("T1", list[0].Tariff.Name);
    }
}

/// <summary>M16: повтор транзакції провайдера на іншій спробі має бути розпізнаний як дубль ще до зарахування.</summary>
public sealed class ReplayedProviderTransactionTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task GatewayCallback_SameProviderTxOnOtherInvoice_DuplicateAuditedAndBalanceOnce()
    {
        var user = await _t.AddUserAsync(balance: 0);
        var inv1 = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 100, PaymentChannel.Card, "a");
        var inv2 = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 100, PaymentChannel.Card, "b");
        await _t.Payments.StartGatewayPaymentAsync(inv1.Id, user.Id, PaymentChannel.Card);
        await _t.Payments.StartGatewayPaymentAsync(inv2.Id, user.Id, PaymentChannel.Card);
        var attempts = await _t.Db.PaymentAttempts.OrderBy(a => a.Id).Select(a => a.Id).ToListAsync();

        await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attempts[0], true, "TX-REPLAY", 100m, null));
        var replay = await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attempts[1], true, "TX-REPLAY", 100m, null));

        Assert.Equal(CallbackOutcome.Duplicate, replay);
        await using var fresh = _t.NewContext();
        Assert.Equal(100m, (await fresh.Users.SingleAsync()).Balance);
        Assert.True(await fresh.Audit.AnyAsync(a => a.Action == AuditActions.PaymentDuplicate && a.EntityId == attempts[1].ToString()));
        Assert.Equal(InvoiceStatus.Pending, (await fresh.Invoices.SingleAsync(i => i.Id == inv2.Id)).Status);
    }
}
