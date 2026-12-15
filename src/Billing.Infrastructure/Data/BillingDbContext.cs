using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Billing.Infrastructure.Data;

/// <summary>Рівень зберігання даних: EF Core + SQLite. Реалізує порт <see cref="IBillingDb"/>.</summary>
public class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options), IBillingDb
{
    public DbSet<User> Users => Set<User>();
    public DbSet<OtpCode> OtpCodes => Set<OtpCode>();
    public DbSet<Tariff> Tariffs => Set<Tariff>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SystemSetting> Settings => Set<SystemSetting>();
    public DbSet<ServicePackage> Packages => Set<ServicePackage>();
    public DbSet<UsageRecord> Usage => Set<UsageRecord>();
    public DbSet<ChargingRule> ChargingRules => Set<ChargingRule>();
    public DbSet<TrafficLimit> TrafficLimits => Set<TrafficLimit>();
    public DbSet<AddonOffer> AddonOffers => Set<AddonOffer>();
    public DbSet<BonusEntry> BonusEntries => Set<BonusEntry>();
    public DbSet<BonusMovement> BonusMovements => Set<BonusMovement>();
    public DbSet<BonusPromotion> BonusPromotions => Set<BonusPromotion>();
    public DbSet<BonusExchangeOffer> BonusExchangeOffers => Set<BonusExchangeOffer>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<PaymentAttempt> PaymentAttempts => Set<PaymentAttempt>();
    public DbSet<CryptoInvoice> CryptoInvoices => Set<CryptoInvoice>();
    public DbSet<FinancialTransaction> Transactions => Set<FinancialTransaction>();
    public DbSet<PromoCode> PromoCodes => Set<PromoCode>();
    public DbSet<PromoRedemption> PromoRedemptions => Set<PromoRedemption>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<TicketComment> TicketComments => Set<TicketComment>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<MonitoringEvent> MonitoringEvents => Set<MonitoringEvent>();

    /// <summary>
    /// SQLite не має десяткового типу: decimal зберігається як ціле число десятитисячних
    /// (точно до копійок і відсотків), тому порівняння й сортування в SQL коректні.
    /// </summary>
    private sealed class DecimalAsScaledLongConverter()
        : ValueConverter<decimal, long>(v => (long)Math.Round(v * 10_000m), v => v / 10_000m);

    /// <summary>Усі дати — UTC (NFR-C-4); SQLite повертає Unspecified, тому відновлюємо Kind.</summary>
    private sealed class UtcDateConverter()
        : ValueConverter<DateTime, DateTime>(v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HaveConversion(typeof(DecimalAsScaledLongConverter));
        b.Properties<DateTime>().HaveConversion(typeof(UtcDateConverter));
    }


    /// <summary>
    /// SQLite допускає лише одного записувача. Без черги паралельні SaveChanges отримують SQLITE_BUSY,
    /// і драйвер повторює спроби з паузами — звідси хвости в секунди (див. docs/nfr-measurements.md).
    /// Асинхронний «шлагбаум» на процес ставить записи в чергу без сну й повторів.
    /// </summary>
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (!ChangeTracker.HasChanges()) return 0;
        await WriteGate.WaitAsync(cancellationToken);
        try { return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
        finally { WriteGate.Release(); }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (!ChangeTracker.HasChanges()) return 0;
        WriteGate.Wait();
        try { return base.SaveChanges(acceptAllChangesOnSuccess); }
        finally { WriteGate.Release(); }
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<User>(e =>
        {
            e.HasIndex(x => x.Phone).IsUnique();
            e.Property(x => x.Phone).HasMaxLength(13);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(254);
            e.HasIndex(x => x.Email).IsUnique().HasFilter("Email IS NOT NULL");
            e.Property(x => x.Language).HasMaxLength(5);
        });
        m.Entity<OtpCode>().HasIndex(x => new { x.Phone, x.Purpose });
        m.Entity<Tariff>().Property(x => x.Name).HasMaxLength(80);
        m.Entity<Subscription>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Status });
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasOne(x => x.Tariff).WithMany().HasForeignKey(x => x.TariffId);
        });
        m.Entity<SystemSetting>().HasKey(x => x.Key);
        m.Entity<ServicePackage>().HasIndex(x => new { x.UserId, x.Kind, x.ExpiresAt });
        m.Entity<UsageRecord>().HasIndex(x => new { x.UserId, x.OccurredAt });
        m.Entity<TrafficLimit>().HasIndex(x => x.UserId).IsUnique();
        m.Entity<BonusEntry>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.ExpiresAt });
            e.HasOne(x => x.SourceTransaction).WithMany().HasForeignKey(x => x.SourceTransactionId);
        });
        m.Entity<BonusMovement>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasOne(x => x.RelatedTransaction).WithMany().HasForeignKey(x => x.RelatedTransactionId);
            e.HasOne(x => x.BonusEntry).WithMany().HasForeignKey(x => x.BonusEntryId);
        });
        m.Entity<Invoice>(e =>
        {
            e.HasIndex(x => x.IdemKey).IsUnique();
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.PublicToken).IsUnique();
            e.HasIndex(x => x.TerminalCode).IsUnique().HasFilter("TerminalCode IS NOT NULL");
            e.HasIndex(x => new { x.UserId, x.Status });
            e.HasOne(x => x.Subscription).WithMany().HasForeignKey(x => x.SubscriptionId);
        });
        m.Entity<PaymentAttempt>().HasIndex(x => x.InvoiceId);
        m.Entity<FinancialTransaction>(e =>
        {
            // Унікальний ідентифікатор провайдера — остання лінія захисту від подвійного зарахування (BILL-17).
            e.HasIndex(x => x.ExternalId).IsUnique().HasFilter("ExternalId IS NOT NULL");
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
        });
        m.Entity<PromoCode>().HasIndex(x => x.Code).IsUnique();
        m.Entity<CryptoInvoice>(e =>
        {
            e.HasIndex(x => x.InvoiceId).IsUnique();
            e.HasIndex(x => x.UserId);
        });
        m.Entity<PromoRedemption>(e =>
        {
            e.HasIndex(x => new { x.PromoCodeId, x.UserId }).IsUnique();
            e.HasOne(x => x.Transaction).WithMany().HasForeignKey(x => x.TransactionId);
        });
        m.Entity<Notification>().HasIndex(x => new { x.UserId, x.Channel, x.ReadAt });
        m.Entity<PushSubscription>().HasIndex(x => x.Endpoint).IsUnique();
        m.Entity<PushSubscription>().HasIndex(x => x.UserId);
        m.Entity<PushSubscription>().Property(x => x.Endpoint).HasMaxLength(1000);
        m.Entity<Ticket>(e =>
        {
            e.HasIndex(x => new { x.Status, x.UpdatedAt });
            e.HasMany(x => x.Comments).WithOne().HasForeignKey(c => c.TicketId);
        });
        m.Entity<AuditEntry>().HasIndex(x => x.At);
        m.Entity<MonitoringEvent>().HasIndex(x => x.At);
    }
}
