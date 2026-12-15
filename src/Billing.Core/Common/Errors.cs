namespace Billing.Core.Common;

/// <summary>
/// Помилка бізнес-правила. <see cref="Code"/> — стабільний машинний код (для API та локалізації),
/// <see cref="Exception.Message"/> — пояснення українською.
/// </summary>
public class BillingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Некоректні вхідні дані (формат, межі значень).</summary>
public class ValidationException(string code, string message) : BillingException(code, message);

/// <summary>Об'єкт не знайдено або він недоступний поточному користувачу.</summary>
public class NotFoundException(string code, string message) : BillingException(code, message);

public static class ErrorCodes
{
    public const string InvalidPhone = "INVALID_PHONE";
    public const string PhoneTaken = "PHONE_TAKEN";
    public const string EmailTaken = "EMAIL_TAKEN";
    public const string UserNotFound = "USER_NOT_FOUND";
    public const string WeakPassword = "WEAK_PASSWORD";
    public const string InvalidCredentials = "INVALID_CREDENTIALS";
    public const string InvalidCode = "INVALID_CODE";
    public const string InvalidEmail = "INVALID_EMAIL";
    public const string ConfirmationRequired = "CONFIRMATION_REQUIRED";
    public const string DeletionNotAllowed = "DELETION_NOT_ALLOWED";
    public const string InvalidAmount = "INVALID_AMOUNT";
    public const string InvalidLimit = "INVALID_LIMIT";
    public const string AccountBlocked = "ACCOUNT_BLOCKED";

    public const string TariffNotFound = "TARIFF_NOT_FOUND";
    public const string TariffUnavailable = "TARIFF_UNAVAILABLE";
    public const string TariffAlreadyActive = "TARIFF_ALREADY_ACTIVE";
    public const string NoActiveTariff = "NO_ACTIVE_TARIFF";
    public const string InvalidTariff = "INVALID_TARIFF";
    public const string InvalidSettings = "INVALID_SETTINGS";

    public const string InvoiceNotFound = "INVOICE_NOT_FOUND";
    public const string InvoiceNotPending = "INVOICE_NOT_PENDING";
    public const string InsufficientFunds = "INSUFFICIENT_FUNDS";
    public const string PaymentDeclined = "PAYMENT_DECLINED";
    public const string PromoInvalid = "PROMO_INVALID";
    public const string PromoAlreadyUsed = "PROMO_ALREADY_USED";
    public const string TerminalAmountMismatch = "TERMINAL_AMOUNT_MISMATCH";

    public const string TransactionNotFound = "TRANSACTION_NOT_FOUND";
    public const string RefundNotAllowed = "REFUND_NOT_ALLOWED";
    public const string RefundBlockedBonusSpent = "REFUND_BLOCKED_BONUS_SPENT";
    public const string RefundBlockedBalanceUsed = "REFUND_BLOCKED_BALANCE_USED";
    public const string RefundLimitExceeded = "REFUND_LIMIT_EXCEEDED";
    public const string RefundProviderFailed = "REFUND_PROVIDER_FAILED";

    public const string InsufficientBonuses = "INSUFFICIENT_BONUSES";
    public const string OfferNotFound = "OFFER_NOT_FOUND";

    public const string LimitExceeded = "LIMIT_EXCEEDED";
    public const string PackagesExhausted = "PACKAGES_EXHAUSTED";

    public const string TicketNotFound = "TICKET_NOT_FOUND";
    public const string InvalidTicket = "INVALID_TICKET";
    public const string InvalidImport = "INVALID_IMPORT";
    public const string InvalidPushSubscription = "INVALID_PUSH_SUBSCRIPTION";
}
