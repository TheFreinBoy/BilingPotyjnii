using System.Globalization;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Billing.Tests.Integration;

/// <summary>Адаптери зовнішніх систем і початкове наповнення БД.</summary>
public sealed class InfrastructureTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    // ---------- Симулятор платіжного шлюзу ----------

    [Theory]
    [InlineData("4242 4242 4242 4242", "12/29", "123", true)]
    [InlineData(SimulatedPaymentGateway.DeclineCard, "12/29", "123", false)]
    [InlineData("4242424242424241", "12/29", "123", false)]
    [InlineData("4242424242424242", "13/29", "123", false)]
    [InlineData("4242424242424242", "12/29", "12", false)]
    public void Authorize_TestCards(string card, string expiry, string cvv, bool expected)
    {
        Assert.Equal(expected, SimulatedPaymentGateway.Authorize(card, expiry, cvv).Success);
    }

    [Fact]
    public void SignAndVerify_TamperedPayloadRejected()
    {
        var sig = SimulatedPaymentGateway.Sign("7|true|TX|100.00", "secret");

        Assert.True(SimulatedPaymentGateway.Verify("7|true|TX|100.00", sig, "secret"));
        Assert.False(SimulatedPaymentGateway.Verify("7|true|TX|1000.00", sig, "secret"));
        Assert.False(SimulatedPaymentGateway.Verify("7|true|TX|100.00", sig, "other"));
    }

    [Fact]
    public async Task Gateway_RefundHonoursFailFlag()
    {
        var ok = new SimulatedPaymentGateway(Options.Create(new GatewayOptions { Secret = "s" }));
        var failing = new SimulatedPaymentGateway(Options.Create(new GatewayOptions { Secret = "s", FailRefunds = true }));

        Assert.True((await ok.RefundAsync("TX-1", 10, "r")).Success);
        Assert.False((await failing.RefundAsync("TX-1", 10, "r")).Success);
        Assert.False((await ok.RefundAsync("", 10, "r")).Success);
    }

    [Fact]
    public Task Gateway_CheckoutSignature_VerifiableByCheckoutPage_InvariantCulture() => AssertCheckoutSignatureAsync("");

    /// <summary>
    /// Регресія BUG-01 (docs/bug-report.md): до виправлення 7049b64 CreateCheckoutAsync форматував суму в поточній культурі,
    /// а сторінка /gateway/checkout перевіряє підпис з InvariantCulture. У культурі "uk" (за замовчуванням) "100,00" ≠ "100.00".
    /// </summary>
    [Fact]
    public Task Gateway_CheckoutSignature_VerifiableByCheckoutPage_UkrainianCulture() => AssertCheckoutSignatureAsync("uk-UA");

    private static async Task AssertCheckoutSignatureAsync(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            var gateway = new SimulatedPaymentGateway(Options.Create(new GatewayOptions { Secret = "s" }));

            var session = await gateway.CreateCheckoutAsync(new CheckoutRequest(5, "INV-1", 100m, PaymentChannel.Card, "k", "desc"));

            // Так само, як Billing.Web/Pages/Gateway/Checkout.cshtml.cs будує payload для перевірки.
            var payload = $"5|{100m.ToString("0.00", CultureInfo.InvariantCulture)}";
            var sig = session.RedirectUrl[(session.RedirectUrl.IndexOf("sig=", StringComparison.Ordinal) + 4)..];
            Assert.True(SimulatedPaymentGateway.Verify(payload, sig, "s"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void SecretGenerator_ProducesDigitsAndHex()
    {
        var gen = new SecretGenerator();

        Assert.Matches("^[0-9]{6}$", gen.NumericCode(6));
        Assert.Matches("^[0-9a-f]{48}$", gen.Token());
    }

    [Fact]
    public async Task OutboxSender_WritesMessageThroughOwnScope()
    {
        var user = await _t.AddUserAsync();
        var services = new ServiceCollection();
        var connection = _t.Db.Database.GetDbConnection();
        services.AddDbContext<BillingDbContext>(o => o.UseSqlite(connection));
        await using var provider = services.BuildServiceProvider();
        var sender = new OutboxNotificationSender(provider.GetRequiredService<IServiceScopeFactory>(), _t.Clock,
            NullLogger<OutboxNotificationSender>.Instance);

        await sender.SendAsync(new OutgoingMessage(NotificationChannel.Sms, user.Phone, user.Id, "Тест", "Текст"));

        var outbox = await _t.Center.OutboxAsync(user.Phone);
        Assert.Equal("Тест", Assert.Single(outbox).Title);
    }

    // ---------- Сідер ----------

    [Fact]
    public async Task Seeder_CreatesDemoDataOnceAndDemoScenarioWorks()
    {
        await DbSeeder.SeedAsync(_t.Db, _t.Clock);
        var usersAfterFirst = await _t.Db.Users.CountAsync();
        await DbSeeder.SeedAsync(_t.Db, _t.Clock);

        Assert.Equal(usersAfterFirst, await _t.Db.Users.CountAsync());
        var admin = await _t.Auth.LoginWithPasswordAsync(DbSeeder.AdminPhone, DbSeeder.StaffPassword);
        Assert.Equal(Billing.Core.Accounts.UserRole.Admin, admin.Role);
        Assert.Equal(3, await _t.Db.ChargingRules.CountAsync());

        var demo = await _t.Db.Users.SingleAsync(u => u.Phone == DbSeeder.DemoPhone);
        var r = await _t.Billing.RateUsageAsync(new UsageRequest(DbSeeder.DemoPhone, UsageKind.Data, 300));
        Assert.True(r.Allowed);
        var firstPackage = await _t.Db.Packages.SingleAsync(p => p.Id == r.Deductions[0].PackageId);
        Assert.Equal(PackageSource.Bonus, firstPackage.Source);
        Assert.Equal(demo.Id, firstPackage.UserId);
    }
}
