using System.Security.Cryptography;
using System.Text;
using Billing.Core.Payments;
using Microsoft.Extensions.Options;

namespace Billing.Infrastructure.Adapters;

public sealed class GatewayOptions
{
    /// <summary>Спільний секрет для підпису callback-ів шлюзу (HMAC-SHA256).</summary>
    public string Secret { get; set; } = "dev-gateway-secret-change-me";
    /// <summary>Імітувати відмову провайдера при поверненні коштів (для демонстрації моніторингу).</summary>
    public bool FailRefunds { get; set; }
}

/// <summary>
/// Симулятор зовнішнього платіжного шлюзу (на кшталт LiqPay sandbox). Сторінка оплати шлюзу
/// розміщена окремо від кабінету (/gateway/checkout), білінг не бачить даних картки.
/// </summary>
public sealed class SimulatedPaymentGateway(IOptions<GatewayOptions> options) : IPaymentGateway
{
    /// <summary>Тестова картка, для якої шлюз завжди відмовляє.</summary>
    public const string DeclineCard = "4000000000000002";

    public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken ct = default)
    {
        var sig = Sign(FormattableString.Invariant($"{request.AttemptId}|{request.Amount:0.00}"), options.Value.Secret);
        return Task.FromResult(new CheckoutSession($"/gateway/checkout/{request.AttemptId}?sig={sig}"));
    }

    public Task<GatewayRefundResult> RefundAsync(string providerTxId, decimal amount, string idemKey, CancellationToken ct = default) =>
        Task.FromResult(options.Value.FailRefunds || string.IsNullOrEmpty(providerTxId)
            ? new GatewayRefundResult(false, null, "Provider error: refund rejected (simulated)")
            : new GatewayRefundResult(true, $"RF-{providerTxId}", null));

    /// <summary>Рішення шлюзу щодо авторизації картки (лише для симулятора).</summary>
    public static (bool Success, string? Error) Authorize(string cardNumber, string expiry, string cvv)
    {
        var digits = new string((cardNumber ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length is < 13 or > 19 || !Luhn(digits)) return (false, "Некоректний номер картки");
        if (!System.Text.RegularExpressions.Regex.IsMatch(expiry ?? "", @"^(0[1-9]|1[0-2])/\d{2}$")) return (false, "Некоректний строк дії");
        if (!System.Text.RegularExpressions.Regex.IsMatch(cvv ?? "", @"^\d{3}$")) return (false, "Некоректний CVV");
        if (digits == DeclineCard) return (false, "Відмова банку-емітента: недостатньо коштів на картці");
        return (true, null);
    }

    public static bool Luhn(string digits)
    {
        var sum = 0;
        var alt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var n = digits[i] - '0';
            if (alt) { n *= 2; if (n > 9) n -= 9; }
            sum += n;
            alt = !alt;
        }
        return sum % 10 == 0;
    }

    public static string Sign(string payload, string secret) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

    public static bool Verify(string payload, string signature, string secret) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(payload, secret)), Encoding.ASCII.GetBytes(signature ?? ""));
}
