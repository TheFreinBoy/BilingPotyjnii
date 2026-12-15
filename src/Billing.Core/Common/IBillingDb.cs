using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Common;

/// <summary>
/// Публічний інтерфейс рівня зберігання даних для бізнес-логіки.
/// Реалізація (EF Core + SQLite) знаходиться в Billing.Infrastructure.
/// Один виклик SaveChangesAsync — одна атомарна транзакція БД (NFR-A-2).
/// </summary>
public interface IBillingDb
{
    DbSet<User> Users { get; }
    DbSet<OtpCode> OtpCodes { get; }
    DbSet<Tariff> Tariffs { get; }
    DbSet<Subscription> Subscriptions { get; }
    DbSet<SystemSetting> Settings { get; }
    DbSet<ServicePackage> Packages { get; }
    DbSet<UsageRecord> Usage { get; }
    DbSet<ChargingRule> ChargingRules { get; }
    DbSet<TrafficLimit> TrafficLimits { get; }
    DbSet<AddonOffer> AddonOffers { get; }
    DbSet<BonusEntry> BonusEntries { get; }
    DbSet<BonusMovement> BonusMovements { get; }
    DbSet<BonusPromotion> BonusPromotions { get; }
    DbSet<BonusExchangeOffer> BonusExchangeOffers { get; }
    DbSet<Invoice> Invoices { get; }
    DbSet<PaymentAttempt> PaymentAttempts { get; }
    DbSet<CryptoInvoice> CryptoInvoices { get; }
    DbSet<FinancialTransaction> Transactions { get; }
    DbSet<PromoCode> PromoCodes { get; }
    DbSet<PromoRedemption> PromoRedemptions { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<PushSubscription> PushSubscriptions { get; }
    DbSet<Ticket> Tickets { get; }
    DbSet<TicketComment> TicketComments { get; }
    DbSet<AuditEntry> Audit { get; }
    DbSet<MonitoringEvent> MonitoringEvents { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}
