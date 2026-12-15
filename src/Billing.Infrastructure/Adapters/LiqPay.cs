using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Core.Payments;
using Billing.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Billing.Infrastructure.Adapters;

/// <summary>Вибір платіжного провайдера для карток і гаманців: Simulator (за замовчуванням) або LiqPay.</summary>
public sealed class PaymentsOptions
{
    public string Provider { get; set; } = "Simulator";
}

/// <summary>
/// Ключі LiqPay. Задаються лише змінними середовища / user-secrets (LiqPay__PublicKey, LiqPay__PrivateKey),
/// у репозиторії їх немає. Приватний ключ ніколи не логується і не потрапляє на сторінки.
/// </summary>
public sealed class LiqPayOptions
{
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }
    /// <summary>Тестовий режим (sandbox=1): гроші не списуються. За замовчуванням увімкнено.</summary>
    public bool Sandbox { get; set; } = true;
    /// <summary>Публічна адреса сайту для result_url / server_url, напр. https://potuzhniy.com.</summary>
    public string? PublicBaseUrl { get; set; }
}

/// <summary>Протокол LiqPay API v3: data = base64(JSON), signature = base64(sha1(private_key + data + private_key)).</summary>
public static class LiqPayProtocol
{
    public const string CheckoutUrl = "https://www.liqpay.ua/api/3/checkout";
    public const string RequestUrl = "https://www.liqpay.ua/api/request";
    public const string Origin = "https://www.liqpay.ua";
    public const string TxPrefix = "LP-";

    public static string Encode(IReadOnlyDictionary<string, object?> payload) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload));

    /// <summary>Підпис як у офіційних SDK LiqPay: base64 від бінарного SHA-1.</summary>
    public static string Sign(string data, string privateKey) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(privateKey + data + privateKey)));

    /// <summary>Перевірка підпису в постійному часі (без витоку інформації через час порівняння).</summary>
    public static bool Verify(string? data, string? signature, string privateKey)
    {
        if (string.IsNullOrEmpty(data) || string.IsNullOrEmpty(signature)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Sign(data, privateKey)), Encoding.ASCII.GetBytes(signature));
    }

    public static JsonElement Decode(string data)
    {
        using var doc = JsonDocument.Parse(Convert.FromBase64String(data));
        return doc.RootElement.Clone();
    }

    public static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    public static decimal? Dec(JsonElement e, string name) =>
        decimal.TryParse(Str(e, name), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>Статуси LiqPay → наш результат: true — оплачено, false — відмова, null — ще в процесі.</summary>
    public static bool? MapStatus(string? status) => status switch
    {
        "success" or "sandbox" => true,
        "failure" or "error" or "reversed" => false,
        _ => null, // processing, wait_secure, 3ds_verify, otp_verify, cvv_verify, wait_accept, prepared …
    };
}

/// <summary>Стан інтеграції: увімкнено (провайдер LiqPay + обидва ключі) чи впала на симулятор через відсутні ключі.</summary>
public sealed class LiqPayState(IOptions<PaymentsOptions> payments, IOptions<LiqPayOptions> liqpay)
{
    public bool Requested => string.Equals(payments.Value.Provider, "LiqPay", StringComparison.OrdinalIgnoreCase);
    public bool HasKeys => !string.IsNullOrWhiteSpace(liqpay.Value.PublicKey) && !string.IsNullOrWhiteSpace(liqpay.Value.PrivateKey);
    /// <summary>Оплата карткою йде через LiqPay.</summary>
    public bool Enabled => Requested && HasKeys;
    /// <summary>LiqPay обрано, але ключів немає — працює симулятор (адміністратор бачить попередження).</summary>
    public bool Misconfigured => Requested && !HasKeys;
    public bool Sandbox => liqpay.Value.Sandbox;
    public LiqPayOptions Options => liqpay.Value;
}

/// <summary>HTTP-клієнт серверного API LiqPay (status, refund). У тестах HttpClient отримує фейковий обробник.</summary>
public sealed class LiqPayApi(HttpClient http, IOptions<LiqPayOptions> options)
{
    public async Task<JsonElement> RequestAsync(Dictionary<string, object?> payload, CancellationToken ct = default)
    {
        var o = options.Value;
        payload["public_key"] = o.PublicKey;
        payload["version"] = "3";
        var data = LiqPayProtocol.Encode(payload);
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["data"] = data,
            ["signature"] = LiqPayProtocol.Sign(data, o.PrivateKey ?? ""),
        });
        using var response = await http.PostAsync(LiqPayProtocol.RequestUrl, content, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.Clone();
    }

    public Task<JsonElement> StatusAsync(string orderId, CancellationToken ct = default) =>
        RequestAsync(new Dictionary<string, object?> { ["action"] = "status", ["order_id"] = orderId }, ct);

    public Task<JsonElement> RefundAsync(string orderId, decimal amount, CancellationToken ct = default) =>
        RequestAsync(new Dictionary<string, object?> { ["action"] = "refund", ["order_id"] = orderId, ["amount"] = amount }, ct);
}

/// <summary>
/// Платіжний шлюз LiqPay (Checkout API v3). Білінг не бачить даних картки: абонент переходить на
/// сторінку LiqPay через автоматично відправлену форму (/gateway/liqpay/{attemptId}), результат
/// приходить callback-ом на server_url або перевіряється запитом status на сторінці повернення.
/// </summary>
public sealed class LiqPayGateway(LiqPayState state, LiqPayApi api)
{
    /// <summary>
    /// Унікальний order_id для спроби: номер спроби + HMAC від адреси сайту та ключа ідемпотентності
    /// інвойсу. Різні середовища (локально / сервер) і перестворена база не дають однакових order_id.
    /// </summary>
    public string OrderId(int attemptId, string idemKey) => $"ptz-{attemptId}-{Token(attemptId, idemKey)}";

    public string Token(int attemptId, string idemKey)
    {
        var key = Encoding.UTF8.GetBytes(state.Options.PrivateKey ?? "");
        var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{state.Options.PublicBaseUrl}|{attemptId}|{idemKey}"));
        return Convert.ToHexString(mac)[..12].ToLowerInvariant();
    }

    /// <summary>Номер спроби з order_id ("ptz-{id}-{token}") або null.</summary>
    public static int? AttemptIdFromOrder(string? orderId)
    {
        var parts = (orderId ?? "").Split('-');
        return parts.Length == 3 && parts[0] == "ptz" && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    public CheckoutSession CreateCheckout(CheckoutRequest request) =>
        new($"/gateway/liqpay/{request.AttemptId}?t={Token(request.AttemptId, request.IdemKey)}");

    /// <summary>Поля форми для POST на https://www.liqpay.ua/api/3/checkout.</summary>
    public (string Data, string Signature) BuildCheckoutForm(PaymentAttempt attempt, Invoice invoice, string language, string baseUrl)
    {
        var o = state.Options;
        var root = (string.IsNullOrWhiteSpace(o.PublicBaseUrl) ? baseUrl : o.PublicBaseUrl).TrimEnd('/');
        var token = Token(attempt.Id, invoice.IdemKey);
        var payload = new Dictionary<string, object?>
        {
            ["public_key"] = o.PublicKey,
            ["version"] = "3",
            ["action"] = "pay",
            ["amount"] = invoice.Amount,
            ["currency"] = "UAH",
            ["description"] = $"{invoice.Number} · {invoice.Description}",
            ["order_id"] = OrderId(attempt.Id, invoice.IdemKey),
            ["language"] = language == "en" ? "en" : "uk",
            ["result_url"] = $"{root}/gateway/liqpayresult/{attempt.Id}?t={token}",
            ["server_url"] = $"{root}/api/payments/liqpay/callback",
            ["paytypes"] = attempt.Channel switch
            {
                PaymentChannel.GooglePay => "gpay",
                PaymentChannel.ApplePay => "apay",
                _ => "card",
            },
        };
        if (o.Sandbox) payload["sandbox"] = "1";
        var data = LiqPayProtocol.Encode(payload);
        return (data, LiqPayProtocol.Sign(data, o.PrivateKey ?? ""));
    }

    /// <summary>Повернення через API LiqPay (action=refund) для платежів, що пройшли через LiqPay.</summary>
    public async Task<GatewayRefundResult> RefundAsync(string providerTxId, decimal amount, CancellationToken ct)
    {
        var orderId = providerTxId[LiqPayProtocol.TxPrefix.Length..];
        try
        {
            var r = await api.RefundAsync(orderId, amount, ct);
            var status = LiqPayProtocol.Str(r, "status");
            var ok = LiqPayProtocol.Str(r, "result") == "ok" || status == "reversed";
            return ok
                ? new GatewayRefundResult(true, $"LP-RF-{orderId}", null)
                : new GatewayRefundResult(false, null, $"LiqPay: {LiqPayProtocol.Str(r, "err_description") ?? status ?? "refund rejected"}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new GatewayRefundResult(false, null, $"LiqPay недоступний: {e.GetType().Name}");
        }
    }
}

/// <summary>
/// Порт <see cref="IPaymentGateway"/> для білінгу: LiqPay, якщо налаштовано, інакше симулятор.
/// Повернення маршрутизується за ідентифікатором операції (LP-… — LiqPay, решта — симулятор),
/// тож старі платежі симулятора повертаються й після ввімкнення LiqPay.
/// </summary>
public sealed class RoutingPaymentGateway(LiqPayState state, LiqPayGateway liqpay, SimulatedPaymentGateway simulator) : IPaymentGateway
{
    public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken ct = default) =>
        state.Enabled ? Task.FromResult(liqpay.CreateCheckout(request)) : simulator.CreateCheckoutAsync(request, ct);

    public Task<GatewayRefundResult> RefundAsync(string providerTxId, decimal amount, string idemKey, CancellationToken ct = default) =>
        providerTxId.StartsWith(LiqPayProtocol.TxPrefix, StringComparison.Ordinal)
            ? state.HasKeys
                ? liqpay.RefundAsync(providerTxId, amount, ct)
                : Task.FromResult(new GatewayRefundResult(false, null, "LiqPay не налаштовано: немає ключів для повернення"))
            : simulator.RefundAsync(providerTxId, amount, idemKey, ct);
}

public enum LiqPayOutcome { InvalidSignature, UnknownOrder, Pending, Applied, Declined, Duplicate }

/// <summary>
/// Обробка результатів LiqPay (callback server_url і перевірка status). Підтверджений результат
/// проходить той самий ідемпотентний шлях, що й симулятор: <see cref="PaymentService.HandleGatewayResultAsync"/>.
/// </summary>
public sealed class LiqPayCallbackProcessor(BillingDbContext db, PaymentService payments, LiqPayGateway gateway, LiqPayApi api, LiqPayState state)
{
    public async Task<LiqPayOutcome> HandleCallbackAsync(string? data, string? signature, CancellationToken ct = default)
    {
        if (!state.HasKeys || !LiqPayProtocol.Verify(data, signature, state.Options.PrivateKey!))
            return LiqPayOutcome.InvalidSignature;
        JsonElement payload;
        try { payload = LiqPayProtocol.Decode(data!); }
        catch (Exception e) when (e is FormatException or JsonException) { return LiqPayOutcome.InvalidSignature; }
        return await ApplyAsync(payload, ct);
    }

    /// <summary>Сторінка повернення: якщо callback ще не прийшов (напр. localhost недосяжний для LiqPay) — питаємо status.</summary>
    public async Task<LiqPayOutcome> CheckStatusAsync(PaymentAttempt attempt, Invoice invoice, CancellationToken ct = default)
    {
        if (attempt.Status != AttemptStatus.Pending || !state.HasKeys) return LiqPayOutcome.Duplicate;
        try
        {
            var payload = await api.StatusAsync(gateway.OrderId(attempt.Id, invoice.IdemKey), ct);
            return await ApplyAsync(payload, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return LiqPayOutcome.Pending;
        }
    }

    private async Task<LiqPayOutcome> ApplyAsync(JsonElement payload, CancellationToken ct)
    {
        var orderId = LiqPayProtocol.Str(payload, "order_id");
        var attemptId = LiqPayGateway.AttemptIdFromOrder(orderId);
        if (attemptId is null) return LiqPayOutcome.UnknownOrder;
        var attempt = await db.PaymentAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attemptId, ct);
        if (attempt is null) return LiqPayOutcome.UnknownOrder;
        var invoice = await db.Invoices.AsNoTracking().FirstAsync(i => i.Id == attempt.InvoiceId, ct);
        if (!string.Equals(orderId, gateway.OrderId(attempt.Id, invoice.IdemKey), StringComparison.Ordinal))
            return LiqPayOutcome.UnknownOrder;

        var status = LiqPayProtocol.Str(payload, "status");
        var mapped = LiqPayProtocol.MapStatus(status);
        if (mapped is null) return LiqPayOutcome.Pending;

        // Валюта має бути UAH: інакше сума вважається такою, що не збігається, і платіж відхиляється.
        var amount = LiqPayProtocol.Str(payload, "currency") == "UAH" ? LiqPayProtocol.Dec(payload, "amount") ?? 0m : 0m;
        var result = mapped.Value
            ? new GatewayResult(attempt.Id, true, LiqPayProtocol.TxPrefix + orderId, amount, null)
            : new GatewayResult(attempt.Id, false, null, amount,
                $"LiqPay: {LiqPayProtocol.Str(payload, "err_description") ?? status}");
        return await payments.HandleGatewayResultAsync(result, ct) switch
        {
            CallbackOutcome.Applied => LiqPayOutcome.Applied,
            CallbackOutcome.Duplicate => LiqPayOutcome.Duplicate,
            CallbackOutcome.Pending => LiqPayOutcome.Pending,
            _ => LiqPayOutcome.Declined,
        };
    }
}
