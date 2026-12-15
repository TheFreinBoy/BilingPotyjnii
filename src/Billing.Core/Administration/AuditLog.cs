using Billing.Core.Common;

namespace Billing.Core.Administration;

public interface IAuditLog
{
    /// <summary>Додає запис до поточної одиниці роботи — зберігається разом з бізнес-операцією.</summary>
    void Record(Actor actor, string action, string entityType, object? entityId, string details = "");
}

public sealed class AuditLog(IBillingDb db, TimeProvider clock) : IAuditLog
{
    public void Record(Actor actor, string action, string entityType, object? entityId, string details = "") =>
        db.Audit.Add(new AuditEntry
        {
            At = clock.Now(),
            ActorId = actor.UserId,
            ActorName = actor.Name,
            Action = action,
            EntityType = entityType,
            EntityId = entityId?.ToString(),
            Details = details.Length > 1000 ? details[..1000] : details,
        });
}

/// <summary>Стабільні назви дій журналу подій.</summary>
public static class AuditActions
{
    public const string Login = "auth.login";
    public const string LoginFailed = "auth.login_failed";
    public const string Logout = "auth.logout";
    public const string Register = "auth.register";
    public const string PasswordReset = "auth.password_reset";
    public const string ProfileUpdated = "profile.updated";
    public const string EmailChanged = "profile.email_changed";
    public const string DataExported = "privacy.exported";
    public const string AccountDeleted = "privacy.account_deleted";
    public const string TariffCreated = "tariff.created";
    public const string TariffUpdated = "tariff.updated";
    public const string TariffDeactivated = "tariff.deactivated";
    public const string TariffActivated = "tariff.activated";
    public const string SubscriptionRequested = "subscription.requested";
    public const string SubscriptionActivated = "subscription.activated";
    public const string SubscriptionScheduled = "subscription.scheduled";
    public const string SubscriptionRenewed = "subscription.renewed";
    public const string SubscriptionExpired = "subscription.expired";
    public const string AutoRenewChanged = "subscription.autorenew";
    public const string InvoiceCreated = "invoice.created";
    public const string InvoicePaid = "invoice.paid";
    public const string PaymentFailed = "payment.failed";
    public const string PaymentDuplicate = "payment.duplicate_ignored";
    public const string InvoiceCancelled = "invoice.cancelled";
    public const string PaymentAfterCancel = "payment.rejected_cancelled_invoice";
    public const string TopUp = "balance.topup";
    public const string Charge = "balance.charge";
    public const string Refund = "balance.refund";
    public const string RefundBlocked = "balance.refund_blocked";
    public const string BalanceAdjusted = "balance.adjusted";
    public const string BonusAccrued = "bonus.accrued";
    public const string BonusExchanged = "bonus.exchanged";
    public const string BonusCancelled = "bonus.cancelled";
    public const string RulesChanged = "rules.charging_changed";
    public const string SettingsChanged = "settings.changed";
    public const string PromotionChanged = "promotion.changed";
    public const string LimitChanged = "limit.changed";
    public const string LimitExceeded = "limit.exceeded";
    public const string AccountChanged = "account.changed";
    public const string CryptoRateChanged = "settings.crypto_rate";
    public const string UsageImported = "usage.imported";
    public const string TicketCreated = "ticket.created";
    public const string TicketStatusChanged = "ticket.status";
    public const string TicketCommented = "ticket.comment";
    public const string TicketEscalated = "ticket.escalated";
    public const string SupportCardViewed = "support.card_viewed";
    public const string ReportExported = "report.exported";
    public const string AlertAcknowledged = "monitoring.ack";
}
