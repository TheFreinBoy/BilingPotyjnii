using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Recommendations;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Billing.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Support;

/// <summary>
/// Фікстура: SQLite у пам'яті + усі сервіси бізнес-логіки, зібрані так само, як у
/// DependencyInjection.AddBilling, але з підміненими зовнішніми залежностями
/// (Mock&lt;INotificationSender&gt;, Mock&lt;IPaymentGateway&gt;, FakeClock, детермінований генератор кодів).
/// З'єднання закривається в Dispose після кожного тесту.
/// </summary>
public sealed class TestDb : IDisposable
{
    /// <summary>Мінімальна вартість bcrypt, щоб тести лишалися швидкими (у продукті — 11).</summary>
    static TestDb() => PasswordHasher.WorkFactor = 4;

    private readonly SqliteConnection _connection;

    public BillingDbContext Db { get; }
    public FakeClock Clock { get; } = new();
    public Mock<INotificationSender> Sender { get; } = new();
    public Mock<IPaymentGateway> Gateway { get; } = new();
    public FixedSecrets Secrets { get; } = new();

    public AuditLog Audit { get; }
    public NotificationService Notifications { get; }
    public NotificationTemplates Templates { get; } = new();
    public MonitoringService Monitoring { get; }
    public SettingsService Settings { get; }
    public AuthService Auth { get; }
    public ProfileService Profiles { get; }
    public PrivacyService Privacy { get; }
    public ChargingRulesService Rules { get; }
    public BonusService Bonuses { get; }
    public LedgerService Ledger { get; }
    public TariffService Tariffs { get; }
    public PaymentService Payments { get; }
    public CryptoPaymentService Crypto { get; }
    public BillingService Billing { get; }
    public RecommendationService Recommendations { get; }
    public SupportService Support { get; }
    public AdminService Admin { get; }
    public NotificationCenter Center { get; }

    public TestDb()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        Db = new BillingDbContext(new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(_connection).Options);
        Db.Database.EnsureCreated();

        Gateway.Setup(g => g.CreateCheckoutAsync(It.IsAny<CheckoutRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CheckoutRequest r, CancellationToken _) => new CheckoutSession($"/gateway/checkout/{r.AttemptId}"));
        Gateway.Setup(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayRefundResult(true, "RF-1", null));

        Audit = new AuditLog(Db, Clock);
        Notifications = new NotificationService(Db, Sender.Object, Templates, Clock);
        Monitoring = new MonitoringService(Db, Sender.Object, Clock);
        Settings = new SettingsService(Db, Audit, Clock);
        Auth = new AuthService(Db, Notifications, Secrets, Settings, Audit, Clock);
        Profiles = new ProfileService(Db, Audit, Auth);
        Privacy = new PrivacyService(Db, Audit, Clock);
        Rules = new ChargingRulesService(Db, Audit);
        Bonuses = new BonusService(Db, Notifications, Audit, Clock);
        Ledger = new LedgerService(Db, Bonuses, Rules, Audit, Clock);
        Tariffs = new TariffService(Db, Ledger, Notifications, Audit, Clock);
        Payments = new PaymentService(Db, Gateway.Object, Tariffs, Ledger, Bonuses, Notifications, Monitoring, Settings, Audit, Clock);
        Crypto = new CryptoPaymentService(Db, Payments, Settings, Audit, Clock);
        Billing = new BillingService(Db, Ledger, Bonuses, Rules, Notifications, Audit, Clock);
        Recommendations = new RecommendationService(Db, Notifications, Clock);
        Support = new SupportService(Db, Billing, Bonuses, Notifications, Audit, Clock);
        Admin = new AdminService(Db, Audit, Clock);
        Center = new NotificationCenter(Db, Clock);
    }

    public DateTime Now => Clock.UtcNow;

    // ---------- Будівельники тестових даних ----------

    public async Task<User> AddUserAsync(string phone = "+380671112233", decimal balance = 0, UserRole role = UserRole.Subscriber,
        SubscriberCategory category = SubscriberCategory.Standard)
    {
        var user = new User
        {
            Phone = phone, Name = "Тестовий Абонент", Role = role, Balance = balance, Category = category,
            PasswordHash = PasswordHasher.Hash("Test12345"), CreatedAt = Now,
        };
        Db.Users.Add(user);
        await Db.SaveChangesAsync();
        return user;
    }

    public async Task<Tariff> AddTariffAsync(string name = "Смарт 100", decimal price = 150m, int dataMb = 10240,
        decimal extraMbPrice = 0.05m, SubscriberCategory? category = null, bool active = true)
    {
        var t = new Tariff
        {
            Name = name, Description = "", MonthlyPrice = price, DataMbIncluded = dataMb, MinutesIncluded = 300, SmsIncluded = 100,
            ExtraMbPrice = extraMbPrice, ExtraMinutePrice = 1.5m, ExtraSmsPrice = 1m, RoamingMbPrice = 2m,
            TargetCategory = category, IsActive = active, Version = 1, EffectiveFrom = Now, CreatedAt = Now, UpdatedAt = Now,
        };
        Db.Tariffs.Add(t);
        await Db.SaveChangesAsync();
        return t;
    }

    public async Task<Subscription> AddActiveSubscriptionAsync(User user, Tariff tariff, int daysLeft = 10, bool autoRenew = true)
    {
        var s = new Subscription
        {
            UserId = user.Id, TariffId = tariff.Id, TariffVersion = tariff.Version, TariffName = tariff.Name, Price = tariff.MonthlyPrice,
            Status = SubscriptionStatus.Active, AutoRenew = autoRenew, CreatedAt = Now.AddDays(-20), StartAt = Now.AddDays(-20),
            EndAt = Now.AddDays(daysLeft),
        };
        Db.Subscriptions.Add(s);
        await Db.SaveChangesAsync();
        return s;
    }

    public async Task<ServicePackage> AddPackageAsync(User user, int remaining, int daysLeft, PackageSource source = PackageSource.Tariff,
        PackageKind kind = PackageKind.Data, string name = "пакет")
    {
        var p = new ServicePackage
        {
            UserId = user.Id, Name = name, Kind = kind, Source = source, Total = remaining, Remaining = remaining,
            CreatedAt = Now, ExpiresAt = Now.AddDays(daysLeft),
        };
        Db.Packages.Add(p);
        await Db.SaveChangesAsync();
        return p;
    }

    public async Task<BonusPromotion> AddPromotionAsync(decimal minTopUp = 100, decimal percent = 5, int validDays = 30)
    {
        var p = new BonusPromotion { Name = $"Кешбек {percent}%", MinTopUp = minTopUp, Percent = percent, ValidDays = validDays, IsActive = true };
        Db.BonusPromotions.Add(p);
        await Db.SaveChangesAsync();
        return p;
    }

    /// <summary>Свіжий контекст на тому ж з'єднанні — перевіряємо стан саме в БД, а не в кеші трекера.</summary>
    public BillingDbContext NewContext() =>
        new(new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(_connection).Options);

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }
}

/// <summary>Детермінований генератор: код завжди відомий тесту.</summary>
public sealed class FixedSecrets : ISecretGenerator
{
    public string NextCode { get; set; } = "123456";
    public string NumericCode(int digits) => NextCode;
    public string Token(int bytes = 24) => new('a', bytes * 2);
}
