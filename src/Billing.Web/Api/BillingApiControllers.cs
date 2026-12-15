using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Payments;
using Billing.Core.Recommendations;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Billing.Infrastructure.Adapters;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Billing.Web.Api;

/// <summary>Залишки та баланс абонента для зовнішніх систем.</summary>
[ApiController]
[Route("api/subscribers")]
[ApiKey]
public sealed class SubscribersApiController(BillingService billing, Billing.Infrastructure.Data.BillingDbContext db) : ControllerBase
{
    /// <summary>Отримати баланс, бонуси, поточний тариф і залишки пакетів абонента.</summary>
    /// <param name="phone">Номер у форматі +380XXXXXXXXX.</param>
    [HttpGet("{phone}/balance")]
    [ProducesResponseType<BalanceDto>(200)]
    [ProducesResponseType(404)]
    public async Task<BalanceDto> Balance(string phone, CancellationToken ct)
    {
        var normalized = PhoneNumber.Normalize(phone);
        var user = db.Users.FirstOrDefault(u => u.Phone == normalized && u.Role == UserRole.Subscriber)
                   ?? throw new Billing.Core.Common.NotFoundException(Billing.Core.Common.ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var o = await billing.OverviewAsync(user.Id, ct);
        return new BalanceDto(o.User.Phone, o.User.Balance, o.BonusBalance, o.Active?.TariffName, o.Active?.EndAt,
            o.Remaining.DataMb, o.Remaining.Minutes, o.Remaining.Sms, o.Limit.Enabled ? o.Limit.LimitMb : null, o.Limit.Status);
    }
}

public sealed record BalanceDto(string Phone, decimal Balance, decimal Bonus, string? Tariff, DateTime? PeriodEnd,
    int DataMb, int Minutes, int Sms, int? MonthlyLimitMb, LimitStatus LimitStatus);

/// <summary>Онлайн-тарифікація споживання для мережевих елементів (Rating Engine).</summary>
[ApiController]
[Route("api/rating")]
[ApiKey]
public sealed class RatingApiController(BillingService billing) : ControllerBase
{
    /// <summary>
    /// Запит на списання N одиниць (МБ / хвилин / SMS). Відповідь: дозволити чи заборонити та з яких пакетів списано.
    /// Код LIMIT_EXCEEDED — місячний ліміт вичерпано.
    /// </summary>
    [HttpPost("usage")]
    [ProducesResponseType<UsageResponse>(200)]
    public Task<UsageResponse> Usage([FromBody] UsageRequestDto request, CancellationToken ct) =>
        billing.RateUsageAsync(new UsageRequest(request.Phone, request.Kind, request.Amount, UsageSource.Network, request.Details ?? ""), ct);
}

public sealed record UsageRequestDto(string Phone, UsageKind Kind, int Amount, string? Details);

/// <summary>Каталог тарифів.</summary>
[ApiController]
[Route("api/tariffs")]
public sealed class TariffsApiController(TariffService tariffs) : ControllerBase
{
    /// <summary>Активні тарифи для категорії абонента; accountType звужує каталог до передплати/контракту.</summary>
    [HttpGet]
    public async Task<IEnumerable<TariffDto>> List([FromQuery] SubscriberCategory category = SubscriberCategory.Standard,
        [FromQuery] CatalogFilter filter = CatalogFilter.All, [FromQuery] AccountType? accountType = null, CancellationToken ct = default) =>
        (await tariffs.CatalogAsync(category, filter, accountType, ct)).Select(t => new TariffDto(t.Id, t.Name, t.Description, t.MonthlyPrice,
            t.DataMbIncluded, t.MinutesIncluded, t.SmsIncluded, t.Version, t.TargetCategory, t.AccountType));
}

public sealed record TariffDto(int Id, string Name, string Description, decimal MonthlyPrice, int DataMb, int Minutes, int Sms,
    int Version, SubscriberCategory? TargetCategory, AccountType? AccountType = null);

/// <summary>Інвойси поточного абонента (cookie-автентифікація кабінету).</summary>
[ApiController]
[Route("api/invoices")]
[Authorize(Policy = Policies.Subscriber)]
public sealed class InvoicesApiController(PaymentService payments, TariffService tariffs) : ControllerBase
{
    /// <summary>Створити інвойс на поповнення. Повторний запит з тим самим idemKey повертає той самий інвойс.</summary>
    [HttpPost("topup")]
    public async Task<InvoiceDto> TopUp([FromBody] TopUpDto dto, CancellationToken ct) =>
        InvoiceDto.From(await payments.CreateTopUpInvoiceAsync(User.UserId(), dto.Amount, dto.Channel, dto.IdemKey, ct));

    /// <summary>Створити інвойс на підключення тарифу (або запланувати перехід з наступного періоду).</summary>
    [HttpPost("tariff")]
    public async Task<ActionResult<InvoiceDto?>> Tariff([FromBody] ConnectDto dto, CancellationToken ct)
    {
        var r = await tariffs.RequestConnectAsync(User.UserId(), dto.TariffId, dto.IdemKey, dto.Mode, ct);
        return r.Invoice is null ? Accepted() : InvoiceDto.From(r.Invoice);
    }

    /// <summary>Інвойс за ідентифікатором.</summary>
    [HttpGet("{id:int}")]
    public async Task<InvoiceDto> Get(int id, CancellationToken ct) => InvoiceDto.From(await payments.GetInvoiceAsync(id, User.UserId(), ct));
}

public sealed record TopUpDto(decimal Amount, PaymentChannel Channel, string IdemKey);
public sealed record ConnectDto(int TariffId, string IdemKey, ChangeMode Mode = ChangeMode.Immediately);

public sealed record InvoiceDto(int Id, string Number, InvoicePurpose Purpose, decimal Amount, InvoiceStatus Status, string IdemKey,
    string? TerminalCode, DateTime CreatedAt, DateTime? PaidAt)
{
    public static InvoiceDto From(Invoice i) => new(i.Id, i.Number, i.Purpose, i.Amount, i.Status, i.IdemKey, i.TerminalCode, i.CreatedAt, i.PaidAt);
}

/// <summary>Callback-и платіжних провайдерів.</summary>
[ApiController]
[Route("api/payments")]
public sealed class PaymentsApiController(PaymentService payments, IOptions<GatewayOptions> gateway) : ControllerBase
{
    /// <summary>
    /// Підтвердження результату оплати від шлюзу. Заголовок X-Signature = HMAC-SHA256("attemptId|success|providerTxId|amount").
    /// Повторний callback з тим самим providerTxId не змінює баланс (відповідь Duplicate).
    /// </summary>
    [HttpPost("callback")]
    public async Task<ActionResult<CallbackOutcome>> Callback([FromBody] GatewayCallbackDto dto, [FromHeader(Name = "X-Signature")] string? signature, CancellationToken ct)
    {
        var payload = $"{dto.AttemptId}|{dto.Success.ToString().ToLowerInvariant()}|{dto.ProviderTxId}|{dto.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}";
        if (!SimulatedPaymentGateway.Verify(payload, signature ?? "", gateway.Value.Secret))
            return Unauthorized(new ProblemDetails { Status = 401, Title = "INVALID_SIGNATURE" });
        return await payments.HandleGatewayResultAsync(new GatewayResult(dto.AttemptId, dto.Success, dto.ProviderTxId, dto.Amount, dto.Error), ct);
    }

    /// <summary>Підтвердження оплати з термінального сервісу за кодом платежу.</summary>
    [HttpPost("terminal/confirm")]
    [ApiKey]
    public Task<CallbackOutcome> Terminal([FromBody] TerminalConfirmDto dto, CancellationToken ct) =>
        payments.ConfirmTerminalAsync(dto.Code, dto.Amount, dto.ExternalId, ct);
}

public sealed record GatewayCallbackDto(int AttemptId, bool Success, string? ProviderTxId, decimal Amount, string? Error);
public sealed record TerminalConfirmDto(string Code, decimal Amount, string ExternalId);

/// <summary>Повернення коштів з каскадним скасуванням бонусів (адміністратор).</summary>
[ApiController]
[Route("api/refunds")]
[Authorize(Policy = Policies.Staff)]
public sealed class RefundsApiController(PaymentService payments) : ControllerBase
{
    /// <summary>Попередній аналіз: які бонуси буде скасовано і чи можливе повернення.</summary>
    [HttpGet("preview/{transactionId:int}")]
    public async Task<object> Preview(int transactionId, CancellationToken ct)
    {
        var p = await payments.PreviewRefundAsync(transactionId, ct);
        return new { p.Transaction.Id, p.Transaction.Amount, p.BonusToCancel, p.CanRefund, p.BlockCode, p.BlockReason };
    }

    /// <summary>Виконати повернення.</summary>
    [HttpPost]
    public async Task<object> Refund([FromBody] RefundDto dto, CancellationToken ct)
    {
        var tx = await payments.RefundAsync(dto.TransactionId, dto.Reason ?? "", User.Actor(), ct);
        return new { RefundId = tx.Id, tx.Amount, CancelledBonus = tx.BonusAmount, tx.BalanceAfter };
    }
}

public sealed record RefundDto(int TransactionId, string? Reason);

/// <summary>Симулятор тарифів для кабінету (перерахунок без перезавантаження сторінки).</summary>
[ApiController]
[Route("api/recommendations")]
[Authorize(Policy = Policies.Subscriber)]
public sealed class RecommendationsApiController(RecommendationService recommendations, Text text) : ControllerBase
{
    /// <summary>Три рекомендовані тарифи для заданого профілю споживання.</summary>
    [HttpPost("simulate")]
    public async Task<IEnumerable<object>> Simulate([FromBody] UsageProfile profile, CancellationToken ct) =>
        (await recommendations.RecommendAsync(User.UserId(), profile, ct)).Select(r => new
        {
            r.Tariff.Id, r.Tariff.Name, r.Tariff.MonthlyPrice, Total = r.Cost.Total, r.Cost.Subscription,
            Extra = r.Cost.ExtraData + r.Cost.ExtraVoice + r.Cost.ExtraSms, r.Cost.Roaming, r.Savings,
            Reason = text.Reason(r.Reasons), ReasonKeys = r.Reasons.Select(p => p.Key), r.IsCurrent,
        });
}

/// <summary>Пошук абонента для панелі техпідтримки (AJAX, NFR-U-4).</summary>
[ApiController]
[Route("api/support")]
[Authorize(Policy = Policies.Staff)]
public sealed class SupportApiController(SupportService support) : ControllerBase
{
    /// <summary>Пошук за частиною номера або іменем (до 20 результатів).</summary>
    [HttpGet("search")]
    public Task<List<SubscriberHit>> Search([FromQuery] string? q, CancellationToken ct) => support.SearchAsync(q, ct);
}

/// <summary>Push-стрічка поточного абонента для браузерних сповіщень (wwwroot/js/push.js опитує кожні 15 с).</summary>
[ApiController]
[Route("api/me/notifications")]
[Authorize(Policy = Policies.Subscriber)]
public sealed class MyNotificationsApiController(Billing.Core.Notifications.NotificationCenter center) : ControllerBase
{
    /// <summary>Нові push-повідомлення з Id &gt; after. Без after — лише lastId (стартова точка опитування).</summary>
    [HttpGet]
    public async Task<PushFeedDto> Get([FromQuery] int? after, CancellationToken ct)
    {
        var feed = await center.PushFeedAsync(User.UserId(), after, 20, ct);
        return new PushFeedDto(feed.LastId, feed.Unread,
            feed.Items.Select(n => new PushItemDto(n.Id, n.Title, n.Body, n.CreatedAt)).ToList());
    }
}

public sealed record PushItemDto(int Id, string Title, string Body, DateTime CreatedAt);
public sealed record PushFeedDto(int LastId, int Unread, IReadOnlyList<PushItemDto> Items);

/// <summary>Callback симульованого крипто-провайдера: надходження на демо-адресу крипто-рахунку.</summary>
[ApiController]
[Route("api/payments/crypto")]
public sealed class CryptoCallbackApiController(CryptoPaymentService crypto, IOptions<GatewayOptions> gateway) : ControllerBase
{
    /// <summary>Підпис payload для X-Signature: HMAC-SHA256("cryptoInvoiceId|txHash|cryptoAmount") спільним секретом шлюзу.</summary>
    public static string Payload(int cryptoInvoiceId, string txHash, decimal cryptoAmount) =>
        FormattableString.Invariant($"{cryptoInvoiceId}|{txHash}|{cryptoAmount:0.########}");

    /// <summary>
    /// Надходження коштів. Той самий ідемпотентний шлях, що й для карток: повторний callback з тим самим
    /// txHash повертає Duplicate; прострочений рахунок (курс фіксується на 15 хв) — Declined.
    /// </summary>
    [HttpPost("callback")]
    public async Task<ActionResult<CallbackOutcome>> Callback([FromBody] CryptoCallbackDto dto, [FromHeader(Name = "X-Signature")] string? signature, CancellationToken ct)
    {
        if (!SimulatedPaymentGateway.Verify(Payload(dto.CryptoInvoiceId, dto.TxHash, dto.CryptoAmount), signature ?? "", gateway.Value.Secret))
            return Unauthorized(new ProblemDetails { Status = 401, Title = "INVALID_SIGNATURE" });
        return await crypto.HandleDepositAsync(dto.CryptoInvoiceId, dto.TxHash, dto.CryptoAmount, ct);
    }
}

public sealed record CryptoCallbackDto(int CryptoInvoiceId, string TxHash, decimal CryptoAmount);

/// <summary>
/// Callback LiqPay (server_url): форма з полями data і signature. Підпис перевіряється в постійному часі;
/// результат проходить спільний ідемпотентний шлях оплати — повторний callback не зараховується двічі.
/// </summary>
[ApiController]
[Route("api/payments/liqpay")]
public sealed class LiqPayCallbackApiController(LiqPayCallbackProcessor processor) : ControllerBase
{
    [HttpPost("callback")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> Callback([FromForm] string? data, [FromForm] string? signature, CancellationToken ct) =>
        await processor.HandleCallbackAsync(data, signature, ct) switch
        {
            LiqPayOutcome.InvalidSignature => Unauthorized(new ProblemDetails { Status = 401, Title = "INVALID_SIGNATURE" }),
            LiqPayOutcome.UnknownOrder => NotFound(new ProblemDetails { Status = 404, Title = "ORDER_NOT_FOUND" }),
            var outcome => Ok(new { outcome = outcome.ToString() }),
        };
}
