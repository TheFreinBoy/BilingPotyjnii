using Billing.Core.Accounts;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Payments;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Mocks;

/// <summary>
/// US6 · BILL-9: платіжний шлюз (IPaymentGateway) — stub із заздалегідь заданою відповіддю
/// (успіх або відмова провайдера) і mock для перевірки переданих аргументів.
/// </summary>
public sealed class PaymentGatewayStubTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Actor _admin = new(999, "admin", UserRole.Admin);

    public void Dispose() => _t.Dispose();

    private async Task<(User User, FinancialTransaction TopUp, BonusEntry Bonus)> ArrangeCardTopUpAsync()
    {
        var user = await _t.AddUserAsync(balance: 300);
        var tx = new FinancialTransaction
        {
            UserId = user.Id, Type = TransactionType.TopUp, Channel = PaymentChannel.Card, Amount = 200, MoneyAmount = 200,
            BalanceAfter = 300, ExternalId = "PROV-777", CreatedAt = _t.Now, Description = "Поповнення",
        };
        _t.Db.Transactions.Add(tx);
        await _t.Db.SaveChangesAsync();
        var bonus = new BonusEntry
        {
            UserId = user.Id, Type = BonusType.Cashback, Amount = 10, Remaining = 10, CreatedAt = _t.Now,
            ExpiresAt = _t.Now.AddDays(30), SourceTransactionId = tx.Id,
        };
        _t.Db.BonusEntries.Add(bonus);
        await _t.Db.SaveChangesAsync();
        return (user, tx, bonus);
    }

    [Fact]
    public async Task Refund_ProviderRejects_ThrowsAndStateUnchanged()
    {
        var (user, tx, _) = await ArrangeCardTopUpAsync();
        _t.Gateway.Setup(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayRefundResult(false, null, "provider down"));

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Payments.RefundAsync(tx.Id, "тест", _admin));

        Assert.Equal(ErrorCodes.RefundProviderFailed, ex.Code);
        await using var fresh = _t.NewContext();
        Assert.Equal(300m, (await fresh.Users.SingleAsync(u => u.Id == user.Id)).Balance);
        Assert.Equal(10m, (await fresh.BonusEntries.SingleAsync()).Remaining);
        Assert.Equal(TransactionStatus.Completed, (await fresh.Transactions.SingleAsync(t => t.Id == tx.Id)).Status);
        Assert.True(await fresh.MonitoringEvents.AnyAsync(e => e.Source == "payments.refund"));
    }

    [Fact]
    public async Task Refund_ProviderAccepts_CallsGatewayOnceWithProviderTxAndAmount()
    {
        var (_, tx, _) = await ArrangeCardTopUpAsync();

        await _t.Payments.RefundAsync(tx.Id, "тест", _admin);

        _t.Gateway.Verify(g => g.RefundAsync("PROV-777", 200m, $"refund-{tx.Id}", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Refund_ProviderAccepts_BonusCancelledBeforeMoneyReturned()
    {
        var (user, tx, bonus) = await ArrangeCardTopUpAsync();

        var refund = await _t.Payments.RefundAsync(tx.Id, "тест", _admin);

        await using var fresh = _t.NewContext();
        Assert.Equal(100m, (await fresh.Users.SingleAsync(u => u.Id == user.Id)).Balance);
        var b = await fresh.BonusEntries.SingleAsync(e => e.Id == bonus.Id);
        Assert.Equal(BonusStatus.Cancelled, b.Status);
        Assert.Equal(0m, b.Remaining);
        Assert.Equal(10m, refund.BonusAmount);
        Assert.Equal(TransactionStatus.Refunded, (await fresh.Transactions.SingleAsync(t => t.Id == tx.Id)).Status);
    }

    [Fact]
    public async Task Refund_TerminalTopUp_GatewayNotCalled()
    {
        var user = await _t.AddUserAsync(balance: 100);
        var tx = new FinancialTransaction
        {
            UserId = user.Id, Type = TransactionType.TopUp, Channel = PaymentChannel.Terminal, Amount = 50, MoneyAmount = 50,
            ExternalId = "TERM-1", CreatedAt = _t.Now,
        };
        _t.Db.Transactions.Add(tx);
        await _t.Db.SaveChangesAsync();

        await _t.Payments.RefundAsync(tx.Id, "", _admin);

        _t.Gateway.Verify(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartGatewayPayment_PassesInvoiceAmountChannelAndIdemKey()
    {
        var user = await _t.AddUserAsync();
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 100m, PaymentChannel.GooglePay, "idem-1");

        var session = await _t.Payments.StartGatewayPaymentAsync(invoice.Id, user.Id, PaymentChannel.GooglePay);

        Assert.StartsWith("/gateway/checkout/", session.RedirectUrl);
        _t.Gateway.Verify(g => g.CreateCheckoutAsync(
            It.Is<CheckoutRequest>(r => r.Amount == 100m && r.Channel == PaymentChannel.GooglePay && r.IdemKey == "idem-1"),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
