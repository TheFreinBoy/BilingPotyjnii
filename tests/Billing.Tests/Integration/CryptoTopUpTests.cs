using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Core.Payments;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Billing.Tests.Integration;

/// <summary>
/// Поповнення через симульованого крипто-провайдера: рахунок завжди в гривні (Spec 2.4), курс фіксується
/// на 15 хвилин, callback проходить спільний ідемпотентний шлях оплати (BILL-17).
/// </summary>
public sealed class CryptoTopUpTests : IDisposable
{
    private readonly TestDb _t = new();
    private const string Phone = "+380671112233";

    public void Dispose() => _t.Dispose();

    // ---------- Конвертація ----------

    [Theory]
    [InlineData(100, 41.5, CryptoAsset.USDT, 2.41)]       // 2.4096… → вгору до центів
    [InlineData(415, 41.5, CryptoAsset.USDT, 10.00)]
    [InlineData(1000, 4200000, CryptoAsset.BTC, 0.00023810)] // 0.000238095… → вгору до 8 знаків
    [InlineData(300, 150000, CryptoAsset.ETH, 0.002)]
    public void ToCrypto_RoundsUpToAssetPrecision(decimal uah, decimal rate, CryptoAsset asset, decimal expected)
    {
        Assert.Equal(expected, CryptoPaymentService.ToCrypto(uah, rate, asset));
    }

    [Theory]
    [InlineData(2.41, 41.5, 100.02)]       // 100.015 → копійки
    [InlineData(0.00023810, 4200000, 1000.02)]
    public void ToUah_RoundsToKopecks(decimal crypto, decimal rate, decimal expected)
    {
        Assert.Equal(expected, CryptoPaymentService.ToUah(crypto, rate));
    }

    [Fact]
    public void ToCrypto_PaidAmountAlwaysCoversInvoice()
    {
        foreach (var uah in new[] { 1m, 33.33m, 99.99m, 250m, 1234.56m })
            Assert.True(CryptoPaymentService.ToUah(CryptoPaymentService.ToCrypto(uah, 41.5m, CryptoAsset.USDT), 41.5m) >= uah);
    }

    [Fact]
    public void DemoAddress_DeterministicAndMarkedAsSimulation()
    {
        var a = CryptoPaymentService.DemoAddress(CryptoAsset.USDT, "INV-1");

        Assert.Equal(a, CryptoPaymentService.DemoAddress(CryptoAsset.USDT, "INV-1"));
        Assert.NotEqual(a, CryptoPaymentService.DemoAddress(CryptoAsset.USDT, "INV-2"));
        Assert.StartsWith("SIM-", a);
    }

    // ---------- Рахунок і callback ----------

    [Fact]
    public async Task Create_LocksRateFor15MinutesAndIsIdempotent()
    {
        var user = await _t.AddUserAsync(Phone);

        var first = await _t.Crypto.CreateAsync(user.Id, 415m, CryptoAsset.USDT, "k-1");
        var again = await _t.Crypto.CreateAsync(user.Id, 415m, CryptoAsset.USDT, "k-1");

        Assert.Equal(first.Id, again.Id);
        Assert.Equal((41.5m, 10m), (first.Rate, first.CryptoAmount));
        Assert.Equal(_t.Now.AddMinutes(15), first.ExpiresAt);
        Assert.Equal(PaymentChannel.Crypto, (await _t.Db.Invoices.SingleAsync()).Channel);
    }

    [Fact]
    public async Task Deposit_CreditsBalanceInUahOnce_AndAudits()
    {
        // Arrange
        var user = await _t.AddUserAsync(Phone, balance: 40);
        var c = await _t.Crypto.CreateAsync(user.Id, 415m, CryptoAsset.USDT, "k-1");

        // Act
        var outcome = await _t.Crypto.HandleDepositAsync(c.Id, "abc123", c.CryptoAmount);

        // Assert
        Assert.Equal(CallbackOutcome.Applied, outcome);
        await using var fresh = _t.NewContext();
        Assert.Equal(455m, (await fresh.Users.SingleAsync()).Balance);
        var tx = await fresh.Transactions.SingleAsync();
        Assert.Equal((TransactionType.TopUp, PaymentChannel.Crypto, 415m), (tx.Type, tx.Channel, tx.Amount));
        Assert.Equal(CryptoInvoiceStatus.Paid, (await fresh.CryptoInvoices.SingleAsync()).Status);
        Assert.True(await fresh.Audit.AnyAsync(a => a.Action == AuditActions.TopUp));
    }

    [Fact]
    public async Task Deposit_DuplicateCallback_Ignored()
    {
        var user = await _t.AddUserAsync(Phone, balance: 0);
        var c = await _t.Crypto.CreateAsync(user.Id, 200m, CryptoAsset.ETH, "k-1");
        await _t.Crypto.HandleDepositAsync(c.Id, "dup-hash", c.CryptoAmount);

        var second = await _t.Crypto.HandleDepositAsync(c.Id, "dup-hash", c.CryptoAmount);

        Assert.Equal(CallbackOutcome.Duplicate, second);
        await using var fresh = _t.NewContext();
        Assert.Equal(200m, (await fresh.Users.SingleAsync()).Balance);
        Assert.Equal(1, await fresh.Transactions.CountAsync());
    }

    [Fact]
    public async Task Deposit_AfterRateHoldExpired_RejectedAndNotCredited()
    {
        var user = await _t.AddUserAsync(Phone, balance: 0);
        var c = await _t.Crypto.CreateAsync(user.Id, 200m, CryptoAsset.BTC, "k-1");
        _t.Clock.Advance(TimeSpan.FromMinutes(16));

        var outcome = await _t.Crypto.HandleDepositAsync(c.Id, "late", c.CryptoAmount);

        Assert.Equal(CallbackOutcome.Declined, outcome);
        await using var fresh = _t.NewContext();
        Assert.Equal(0m, (await fresh.Users.SingleAsync()).Balance);
        Assert.Equal(CryptoInvoiceStatus.Expired, (await fresh.CryptoInvoices.SingleAsync()).Status);
        Assert.Equal(AttemptStatus.Failed, (await fresh.PaymentAttempts.SingleAsync()).Status);
    }

    [Fact]
    public async Task Deposit_Underpaid_Declined()
    {
        var user = await _t.AddUserAsync(Phone, balance: 0);
        var c = await _t.Crypto.CreateAsync(user.Id, 415m, CryptoAsset.USDT, "k-1");

        var outcome = await _t.Crypto.HandleDepositAsync(c.Id, "short", c.CryptoAmount - 0.01m);

        Assert.Equal(CallbackOutcome.Declined, outcome);
        Assert.Equal(0m, (await _t.NewContext().Users.SingleAsync()).Balance);
    }

    [Fact]
    public async Task Deposit_AppliesTopUpCashback()
    {
        var user = await _t.AddUserAsync(Phone, balance: 0);
        await _t.AddPromotionAsync(minTopUp: 100, percent: 5);
        var c = await _t.Crypto.CreateAsync(user.Id, 400m, CryptoAsset.USDT, "k-1");

        await _t.Crypto.HandleDepositAsync(c.Id, "bonus-hash", c.CryptoAmount);

        Assert.Equal(20m, await _t.Bonuses.AvailableAsync(user.Id));
    }

    [Fact]
    public async Task SetRate_UsedForNewInvoices_AndAudited()
    {
        var user = await _t.AddUserAsync(Phone);

        await _t.Crypto.SetRateAsync(CryptoAsset.USDT, 40m, Actor.System("admin"));
        var c = await _t.Crypto.CreateAsync(user.Id, 400m, CryptoAsset.USDT, "k-1");

        Assert.Equal((40m, 10m), (c.Rate, c.CryptoAmount));
        Assert.True(await _t.Db.Audit.AnyAsync(a => a.Action == AuditActions.CryptoRateChanged));
        await Assert.ThrowsAsync<ValidationException>(() => _t.Crypto.SetRateAsync(CryptoAsset.BTC, 0m, Actor.System("admin")));
    }
}
