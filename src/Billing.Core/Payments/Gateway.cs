namespace Billing.Core.Payments;

public sealed record CheckoutRequest(int AttemptId, string InvoiceNumber, decimal Amount, PaymentChannel Channel, string IdemKey, string Description);

public sealed record CheckoutSession(string RedirectUrl);

/// <summary>Підтверджений результат від платіжного провайдера (callback).</summary>
public sealed record GatewayResult(int AttemptId, bool Success, string? ProviderTxId, decimal Amount, string? Error);

public sealed record GatewayRefundResult(bool Success, string? RefundId, string? Error);

/// <summary>
/// Порт інтеграції з платіжним шлюзом (LiqPay / Fondy / WayForPay тощо). Білінг не обробляє
/// дані карток: абонент переадресовується на сторінку шлюзу, результат приходить callback-ом.
/// </summary>
public interface IPaymentGateway
{
    Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken ct = default);
    Task<GatewayRefundResult> RefundAsync(string providerTxId, decimal amount, string idemKey, CancellationToken ct = default);
}
