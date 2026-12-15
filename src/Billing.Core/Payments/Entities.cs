using Billing.Core.Tariffs;

namespace Billing.Core.Payments;

public enum InvoicePurpose { TopUp = 0, TariffActivation = 1, TariffRenewal = 2 }

public enum InvoiceStatus { Pending = 0, Paid = 1, Cancelled = 2 }

public enum PaymentChannel { Card = 0, GooglePay = 1, ApplePay = 2, Terminal = 3, Promo = 4, Balance = 5, Crypto = 6 }

/// <summary>Фінансове зобов'язання абонента. IdemKey унікальний — захист від дублювання (NFR-A-3).</summary>
public class Invoice
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int UserId { get; set; }
    public InvoicePurpose Purpose { get; set; }
    public decimal Amount { get; set; }
    public InvoiceStatus Status { get; set; }
    public string IdemKey { get; set; } = "";
    public int? SubscriptionId { get; set; }
    public Subscription? Subscription { get; set; }
    public PaymentChannel? Channel { get; set; }
    /// <summary>Код для оплати в терміналі (FR 2.4.6).</summary>
    public string? TerminalCode { get; set; }
    /// <summary>Довгий невгадуваний токен для публічної квитанції (NFR-S-4).</summary>
    public string PublicToken { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
}

public enum AttemptStatus { Pending = 0, Succeeded = 1, Failed = 2 }

/// <summary>Спроба оплати інвойсу через зовнішній канал.</summary>
public class PaymentAttempt
{
    public int Id { get; set; }
    public int InvoiceId { get; set; }
    public PaymentChannel Channel { get; set; }
    public AttemptStatus Status { get; set; }
    public string? ProviderTxId { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public enum TransactionType
{
    /// <summary>Поповнення основного балансу.</summary>
    TopUp = 0,
    /// <summary>Списання за послугу (бонуси + основний баланс).</summary>
    Charge = 1,
    /// <summary>Пряма оплата інвойсу зовнішнім каналом без зміни балансу.</summary>
    ExternalPayment = 2,
    Refund = 3,
    Adjustment = 4,
}

public enum TransactionStatus { Completed = 0, Refunded = 1 }

/// <summary>Елементарна фінансова операція. ExternalId унікальний (ідентифікатор провайдера).</summary>
public class FinancialTransaction
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public TransactionType Type { get; set; }
    public PaymentChannel? Channel { get; set; }
    /// <summary>Повна сума операції, грн (завжди додатна).</summary>
    public decimal Amount { get; set; }
    /// <summary>Частина, що змінила основний баланс.</summary>
    public decimal MoneyAmount { get; set; }
    /// <summary>Частина, оплачена бонусами.</summary>
    public decimal BonusAmount { get; set; }
    public decimal BalanceAfter { get; set; }
    public TransactionStatus Status { get; set; }
    public int? InvoiceId { get; set; }
    public int? RelatedTransactionId { get; set; }
    public string? ExternalId { get; set; }
    public int? TariffId { get; set; }
    public int? TariffVersion { get; set; }
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class PromoCode
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal BonusAmount { get; set; }
    public int MaxUses { get; set; } = 1000;
    public int UsedCount { get; set; }
    public DateTime ExpiresAt { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PromoRedemption
{
    public int Id { get; set; }
    public int PromoCodeId { get; set; }
    public int UserId { get; set; }
    public int? TransactionId { get; set; }
    public FinancialTransaction? Transaction { get; set; }
    public DateTime CreatedAt { get; set; }
}
