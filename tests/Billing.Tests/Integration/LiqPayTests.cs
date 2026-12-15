using System.Net;
using System.Text;
using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Billing.Tests.Integration;

/// <summary>
/// LiqPay (Checkout API v3, sandbox): підпис, callback з ідемпотентним зарахуванням, звірка суми й валюти,
/// проміжні статуси, перевірка status і повернення через API (HttpClient з фейковим обробником, без мережі),
/// запасний варіант — симулятор, якщо ключів немає.
/// </summary>
public sealed class LiqPayTests : IDisposable
{
    private const string PrivateKey = "sandbox_tEsTpRiVaTeKeY123";
    private readonly TestDb _t = new();
    private readonly FakeHandler _http = new();

    public void Dispose() => _t.Dispose();

    private static LiqPayState State(string provider = "LiqPay", string? pub = "sandbox_i000", string? priv = PrivateKey) =>
        new(Options.Create(new PaymentsOptions { Provider = provider }),
            Options.Create(new LiqPayOptions { PublicKey = pub, PrivateKey = priv, Sandbox = true, PublicBaseUrl = "https://potuzhniy.com" }));

    private (LiqPayGateway Gateway, LiqPayCallbackProcessor Processor) Build(LiqPayState? state = null)
    {
        state ??= State();
        var api = new LiqPayApi(new HttpClient(_http), Options.Create(state.Options));
        var gateway = new LiqPayGateway(state, api);
        return (gateway, new LiqPayCallbackProcessor(_t.Db, _t.Payments, gateway, api, state));
    }

    private async Task<(PaymentAttempt Attempt, Invoice Invoice)> StartCardPaymentAsync(decimal amount = 250m)
    {
        var user = await _t.AddUserAsync(balance: 10m);
        var invoice = await _t.Payments.CreateTopUpInvoiceAsync(user.Id, amount, PaymentChannel.Card, $"k-{Guid.NewGuid():N}");
        await _t.Payments.StartGatewayPaymentAsync(invoice.Id, user.Id, PaymentChannel.Card);
        var attempt = await _t.Db.PaymentAttempts.OrderByDescending(a => a.Id).FirstAsync();
        return (attempt, invoice);
    }

    private static (string Data, string Signature) Callback(string orderId, string status, decimal amount, string currency = "UAH")
    {
        var data = LiqPayProtocol.Encode(new Dictionary<string, object?>
        {
            ["order_id"] = orderId, ["status"] = status, ["amount"] = amount, ["currency"] = currency,
            ["payment_id"] = 123456, ["action"] = "pay",
        });
        return (data, LiqPayProtocol.Sign(data, PrivateKey));
    }

    private async Task<decimal> BalanceAsync(int userId) =>
        (await _t.Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId)).Balance;

    // ---------- Протокол ----------

    [Fact]
    public void Sign_MatchesIndependentlyComputedVector()
    {
        // Еталон обчислено незалежно: printf '%s' "$pk$data$pk" | openssl sha1 -binary | base64
        // (формула офіційних SDK LiqPay: base64(sha1(private_key + data + private_key), бінарний SHA-1).
        const string data = "eyJwdWJsaWNfa2V5Ijoic2FuZGJveF9pMDAwIiwidmVyc2lvbiI6IjMiLCJhY3Rpb24iOiJwYXkiLCJhbW91bnQiOjEwMCwiY3VycmVuY3kiOiJVQUgiLCJkZXNjcmlwdGlvbiI6InRlc3QiLCJvcmRlcl9pZCI6InB0ei0xLWFiYyJ9";

        Assert.Equal("EJn3/RhXcvYN2aJh+7aBGZhZ/ZQ=", LiqPayProtocol.Sign(data, PrivateKey));
        Assert.True(LiqPayProtocol.Verify(data, "EJn3/RhXcvYN2aJh+7aBGZhZ/ZQ=", PrivateKey));
        Assert.False(LiqPayProtocol.Verify(data + "x", "EJn3/RhXcvYN2aJh+7aBGZhZ/ZQ=", PrivateKey));
        Assert.False(LiqPayProtocol.Verify(data, "", PrivateKey));
    }

    [Theory]
    [InlineData("success", true)]
    [InlineData("sandbox", true)]
    [InlineData("failure", false)]
    [InlineData("error", false)]
    [InlineData("reversed", false)]
    [InlineData("processing", null)]
    [InlineData("wait_secure", null)]
    [InlineData("3ds_verify", null)]
    public void MapStatus_CoversFinalAndIntermediateStatuses(string status, bool? expected)
    {
        Assert.Equal(expected, LiqPayProtocol.MapStatus(status));
    }

    [Fact]
    public async Task CheckoutForm_IsSignedSandboxPaymentWithCallbackUrls()
    {
        var (gateway, _) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync(250m);

        var (data, signature) = gateway.BuildCheckoutForm(attempt, invoice, "uk", "http://localhost:5213");
        var payload = LiqPayProtocol.Decode(data);

        Assert.True(LiqPayProtocol.Verify(data, signature, PrivateKey));
        Assert.Equal("pay", LiqPayProtocol.Str(payload, "action"));
        Assert.Equal("1", LiqPayProtocol.Str(payload, "sandbox"));
        Assert.Equal("UAH", LiqPayProtocol.Str(payload, "currency"));
        Assert.Equal(250m, LiqPayProtocol.Dec(payload, "amount"));
        Assert.Equal(gateway.OrderId(attempt.Id, invoice.IdemKey), LiqPayProtocol.Str(payload, "order_id"));
        Assert.Equal("https://potuzhniy.com/api/payments/liqpay/callback", LiqPayProtocol.Str(payload, "server_url"));
        Assert.StartsWith($"https://potuzhniy.com/gateway/liqpayresult/{attempt.Id}?t=", LiqPayProtocol.Str(payload, "result_url"));
        Assert.DoesNotContain(PrivateKey, Encoding.UTF8.GetString(Convert.FromBase64String(data)));
    }

    // ---------- Callback ----------

    [Fact]
    public async Task Callback_BadSignature_RejectedWithoutChanges()
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync();
        var (data, _) = Callback(gateway.OrderId(attempt.Id, invoice.IdemKey), "success", invoice.Amount);

        var outcome = await processor.HandleCallbackAsync(data, "forged-signature");

        Assert.Equal(LiqPayOutcome.InvalidSignature, outcome);
        Assert.Equal(10m, await BalanceAsync(invoice.UserId));
    }

    [Fact]
    public async Task Callback_Success_CreditsOnce_DuplicateIgnored()
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync(250m);
        var (data, signature) = Callback(gateway.OrderId(attempt.Id, invoice.IdemKey), "success", 250m);

        var first = await processor.HandleCallbackAsync(data, signature);
        var second = await processor.HandleCallbackAsync(data, signature);

        Assert.Equal(LiqPayOutcome.Applied, first);
        Assert.Equal(LiqPayOutcome.Duplicate, second);
        Assert.Equal(260m, await BalanceAsync(invoice.UserId));
        var tx = await _t.Db.Transactions.SingleAsync(t => t.InvoiceId == invoice.Id);
        Assert.StartsWith(LiqPayProtocol.TxPrefix, tx.ExternalId);
        Assert.Equal(InvoiceStatus.Paid, (await _t.Db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invoice.Id)).Status);
    }

    [Fact]
    public async Task Callback_SandboxStatus_CountsAsPaid()
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync(100m);
        var (data, signature) = Callback(gateway.OrderId(attempt.Id, invoice.IdemKey), "sandbox", 100m);

        Assert.Equal(LiqPayOutcome.Applied, await processor.HandleCallbackAsync(data, signature));
        Assert.Equal(110m, await BalanceAsync(invoice.UserId));
    }

    [Theory]
    [InlineData(249.99, "UAH")]
    [InlineData(250, "USD")]
    public async Task Callback_AmountOrCurrencyMismatch_Rejected(decimal amount, string currency)
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync(250m);
        var (data, signature) = Callback(gateway.OrderId(attempt.Id, invoice.IdemKey), "success", amount, currency);

        var outcome = await processor.HandleCallbackAsync(data, signature);

        Assert.Equal(LiqPayOutcome.Declined, outcome);
        Assert.Equal(10m, await BalanceAsync(invoice.UserId));
        Assert.Equal(InvoiceStatus.Pending, (await _t.Db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invoice.Id)).Status);
    }

    [Theory]
    [InlineData("processing")]
    [InlineData("wait_secure")]
    [InlineData("3ds_verify")]
    public async Task Callback_IntermediateStatus_LeavesAttemptPending(string status)
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync();
        var (data, signature) = Callback(gateway.OrderId(attempt.Id, invoice.IdemKey), status, invoice.Amount);

        Assert.Equal(LiqPayOutcome.Pending, await processor.HandleCallbackAsync(data, signature));
        Assert.Equal(AttemptStatus.Pending, (await _t.Db.PaymentAttempts.AsNoTracking().FirstAsync(a => a.Id == attempt.Id)).Status);
        Assert.Equal(10m, await BalanceAsync(invoice.UserId));
    }

    [Fact]
    public async Task Callback_Failure_MarksAttemptFailed_InvoiceStaysPayable()
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync();
        var (data, signature) = Callback(gateway.OrderId(attempt.Id, invoice.IdemKey), "failure", invoice.Amount);

        Assert.Equal(LiqPayOutcome.Declined, await processor.HandleCallbackAsync(data, signature));
        Assert.Equal(AttemptStatus.Failed, (await _t.Db.PaymentAttempts.AsNoTracking().FirstAsync(a => a.Id == attempt.Id)).Status);
        Assert.Equal(InvoiceStatus.Pending, (await _t.Db.Invoices.AsNoTracking().FirstAsync(i => i.Id == invoice.Id)).Status);
    }

    [Theory]
    [InlineData("ptz-999-abcdef123456")]
    [InlineData("order-1")]
    public async Task Callback_UnknownOrForgedOrder_NotFound(string orderId)
    {
        var (_, processor) = Build();
        await StartCardPaymentAsync();
        var (data, signature) = Callback(orderId, "success", 250m);

        Assert.Equal(LiqPayOutcome.UnknownOrder, await processor.HandleCallbackAsync(data, signature));
    }

    [Fact]
    public async Task Callback_OrderWithWrongToken_NotFound()
    {
        var (_, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync();
        var (data, signature) = Callback($"ptz-{attempt.Id}-000000000000", "success", invoice.Amount);

        Assert.Equal(LiqPayOutcome.UnknownOrder, await processor.HandleCallbackAsync(data, signature));
        Assert.Equal(10m, await BalanceAsync(invoice.UserId));
    }

    // ---------- Status / Refund через API ----------

    [Fact]
    public async Task CheckStatus_CallbackNotArrived_AppliesFromStatusApi()
    {
        var (gateway, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync(250m);
        _http.Respond($$"""{"result":"ok","status":"sandbox","order_id":"{{gateway.OrderId(attempt.Id, invoice.IdemKey)}}","amount":250,"currency":"UAH"}""");

        var outcome = await processor.CheckStatusAsync(attempt, invoice);

        Assert.Equal(LiqPayOutcome.Applied, outcome);
        Assert.Equal(260m, await BalanceAsync(invoice.UserId));
        var sent = Uri.UnescapeDataString(_http.LastBody!);
        var data = sent.Split('&').First(p => p.StartsWith("data=", StringComparison.Ordinal))["data=".Length..];
        Assert.Equal("status", LiqPayProtocol.Str(LiqPayProtocol.Decode(data), "action"));
    }

    [Fact]
    public async Task CheckStatus_ProviderUnavailable_StaysPending()
    {
        var (_, processor) = Build();
        var (attempt, invoice) = await StartCardPaymentAsync();
        _http.Fail();

        Assert.Equal(LiqPayOutcome.Pending, await processor.CheckStatusAsync(attempt, invoice));
        Assert.Equal(10m, await BalanceAsync(invoice.UserId));
    }

    [Fact]
    public async Task Refund_LiqPayPayment_GoesThroughRefundApi()
    {
        var state = State();
        var (gateway, _) = Build(state);
        var routing = new RoutingPaymentGateway(state, gateway, new SimulatedPaymentGateway(Options.Create(new GatewayOptions())));
        _http.Respond("""{"result":"ok","status":"reversed"}""");

        var result = await routing.RefundAsync("LP-ptz-5-abcdef123456", 100m, "refund-1");

        Assert.True(result.Success);
        var data = Uri.UnescapeDataString(_http.LastBody!).Split('&').First(p => p.StartsWith("data=", StringComparison.Ordinal))["data=".Length..];
        var payload = LiqPayProtocol.Decode(data);
        Assert.Equal("refund", LiqPayProtocol.Str(payload, "action"));
        Assert.Equal("ptz-5-abcdef123456", LiqPayProtocol.Str(payload, "order_id"));
    }

    [Fact]
    public async Task Refund_LiqPayRejects_ReportsFailure()
    {
        var state = State();
        var (gateway, _) = Build(state);
        var routing = new RoutingPaymentGateway(state, gateway, new SimulatedPaymentGateway(Options.Create(new GatewayOptions())));
        _http.Respond("""{"result":"error","status":"error","err_description":"payment not found"}""");

        var result = await routing.RefundAsync("LP-ptz-5-abcdef123456", 100m, "refund-1");

        Assert.False(result.Success);
        Assert.Contains("payment not found", result.Error);
    }

    // ---------- Запасний варіант ----------

    [Fact]
    public async Task Routing_WithoutKeys_FallsBackToSimulator()
    {
        var state = State(priv: null);
        var (gateway, _) = Build(state);
        var routing = new RoutingPaymentGateway(state, gateway, new SimulatedPaymentGateway(Options.Create(new GatewayOptions())));

        var session = await routing.CreateCheckoutAsync(new CheckoutRequest(7, "INV-7", 100m, PaymentChannel.Card, "k7", "Поповнення"));

        Assert.True(state.Misconfigured);
        Assert.False(state.Enabled);
        Assert.StartsWith("/gateway/checkout/7", session.RedirectUrl);
    }

    [Fact]
    public async Task Routing_WithKeys_RedirectsToLiqPayForm()
    {
        var state = State();
        var (gateway, _) = Build(state);
        var routing = new RoutingPaymentGateway(state, gateway, new SimulatedPaymentGateway(Options.Create(new GatewayOptions())));

        var session = await routing.CreateCheckoutAsync(new CheckoutRequest(7, "INV-7", 100m, PaymentChannel.Card, "k7", "Поповнення"));

        Assert.True(state.Enabled);
        Assert.Equal($"/gateway/liqpay/7?t={gateway.Token(7, "k7")}", session.RedirectUrl);
    }

    [Fact]
    public async Task Routing_SimulatorProvider_IgnoresKeys()
    {
        var state = State(provider: "Simulator");
        var (gateway, _) = Build(state);
        var routing = new RoutingPaymentGateway(state, gateway, new SimulatedPaymentGateway(Options.Create(new GatewayOptions())));

        var session = await routing.CreateCheckoutAsync(new CheckoutRequest(7, "INV-7", 100m, PaymentChannel.Card, "k7", "Поповнення"));

        Assert.False(state.Enabled);
        Assert.False(state.Misconfigured);
        Assert.StartsWith("/gateway/checkout/7", session.RedirectUrl);
    }

    /// <summary>Фейковий HTTP-обробник: без мережі, запам'ятовує тіло останнього запиту.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private string _body = "{}";
        private bool _fail;
        public string? LastBody { get; private set; }

        public void Respond(string json) { _body = json; _fail = false; }
        public void Fail() => _fail = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            if (_fail) throw new HttpRequestException("network down");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        }
    }
}
