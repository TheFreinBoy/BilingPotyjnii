using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Tariffs;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Billing.Tests.Integration;

/// <summary>
/// Скасування власного неоплаченого рахунку абонентом: незавершені спроби закриваються, підписка
/// звільняється, а пізні callback-и (симулятор, крипто) гроші не зараховують і фіксуються в аудиті.
/// </summary>
public sealed class InvoiceCancelTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    private async Task<decimal> BalanceAsync(int userId) =>
        (await _t.Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId)).Balance;

    [Fact]
    public async Task Cancel_OwnPendingTopUp_ClosesAttemptsAuditsAndNotifies()
    {
        var user = await _t.AddUserAsync();
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 200m, PaymentChannel.Card, "k1");
        await _t.Payments.StartGatewayPaymentAsync(invoice.Id, user.Id, PaymentChannel.Card);

        await _t.Payments.CancelInvoiceAsync(invoice.Id, user.Id);

        Assert.Equal(InvoiceStatus.Cancelled, (await _t.Db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invoice.Id)).Status);
        var attempt = await _t.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.InvoiceId == invoice.Id);
        Assert.Equal(AttemptStatus.Failed, attempt.Status);
        Assert.True(await _t.Db.Audit.AnyAsync(a => a.Action == AuditActions.InvoiceCancelled && a.EntityId == invoice.Id.ToString()));
        Assert.True(await _t.Db.Notifications.AnyAsync(n => n.UserId == user.Id && n.Type == NotificationTypes.InvoiceCancelled));
    }

    [Fact]
    public async Task Cancel_PaidInvoice_NotAllowed()
    {
        var user = await _t.AddUserAsync();
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 200m, PaymentChannel.Card, "k1");
        await _t.Payments.StartGatewayPaymentAsync(invoice.Id, user.Id, PaymentChannel.Card);
        var attempt = await _t.Db.PaymentAttempts.SingleAsync(a => a.InvoiceId == invoice.Id);
        await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attempt.Id, true, "TX-1", 200m, null));

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Payments.CancelInvoiceAsync(invoice.Id, user.Id));

        Assert.Equal(ErrorCodes.InvoiceNotPending, ex.Code);
        Assert.Equal(200m, await BalanceAsync(user.Id));
    }

    [Fact]
    public async Task Cancel_SomeoneElsesInvoice_NotFound()
    {
        var owner = await _t.AddUserAsync("+380671112233");
        var other = await _t.AddUserAsync("+380931234567");
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(owner.Id, 200m, PaymentChannel.Card, "k1");

        await Assert.ThrowsAsync<NotFoundException>(() => _t.Payments.CancelInvoiceAsync(invoice.Id, other.Id));

        Assert.Equal(InvoiceStatus.Pending, (await _t.Db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invoice.Id)).Status);
    }

    [Fact]
    public async Task GatewayCallbackAfterCancel_DoesNotCredit_AndIsAudited()
    {
        var user = await _t.AddUserAsync(balance: 5m);
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, 200m, PaymentChannel.Card, "k1");
        await _t.Payments.StartGatewayPaymentAsync(invoice.Id, user.Id, PaymentChannel.Card);
        var attempt = await _t.Db.PaymentAttempts.SingleAsync(a => a.InvoiceId == invoice.Id);
        await _t.Payments.CancelInvoiceAsync(invoice.Id, user.Id);

        var outcome = await _t.Payments.HandleGatewayResultAsync(new GatewayResult(attempt.Id, true, "TX-LATE", 200m, null));

        Assert.Equal(CallbackOutcome.Declined, outcome);
        Assert.Equal(5m, await BalanceAsync(user.Id));
        Assert.False(await _t.Db.Transactions.AnyAsync(t => t.ExternalId == "TX-LATE"));
        Assert.True(await _t.Db.Audit.AnyAsync(a => a.Action == AuditActions.PaymentAfterCancel && a.EntityId == invoice.Id.ToString()));
    }

    [Fact]
    public async Task CryptoDepositAfterCancel_DoesNotCredit()
    {
        var user = await _t.AddUserAsync(balance: 5m);
        var crypto = await _t.Crypto.CreateAsync(user.Id, 300m, CryptoAsset.USDT, "kc1");
        await _t.Payments.CancelInvoiceAsync(crypto.InvoiceId, user.Id);

        var outcome = await _t.Crypto.HandleDepositAsync(crypto.Id, "hash-late", crypto.CryptoAmount);

        Assert.Equal(CallbackOutcome.Declined, outcome);
        Assert.Equal(5m, await BalanceAsync(user.Id));
        Assert.Equal(CryptoInvoiceStatus.Expired, (await _t.Db.CryptoInvoices.AsNoTracking().FirstAsync(c => c.Id == crypto.Id)).Status);
        Assert.True(await _t.Db.Audit.AnyAsync(a => a.Action == AuditActions.PaymentAfterCancel));
    }

    [Fact]
    public async Task CancelTariffInvoice_ReleasesReservedSubscription()
    {
        var user = await _t.AddUserAsync();
        var tariff = await _t.AddTariffAsync();
        var connect = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "kt1");
        Assert.Equal(SubscriptionStatus.PendingPayment, connect.Subscription.Status);

        await _t.Payments.CancelInvoiceAsync(connect.Invoice!.Id, user.Id);

        var sub = await _t.Db.Subscriptions.AsNoTracking().FirstAsync(s => s.Id == connect.Subscription.Id);
        Assert.Equal(SubscriptionStatus.Cancelled, sub.Status);
        // Тариф можна підключити знову: новий запит створює новий інвойс, а не повертає скасований.
        var again = await _t.Tariffs.RequestConnectAsync(user.Id, tariff.Id, "kt2");
        Assert.NotEqual(connect.Invoice.Id, again.Invoice!.Id);
        Assert.Equal(InvoiceStatus.Pending, again.Invoice.Status);
    }
}
