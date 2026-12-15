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
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Реєструє рівні бізнес-логіки та зберігання даних.</summary>
    public static IServiceCollection AddBilling(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<BillingDbContext>(o => o.UseSqlite(connectionString));
        services.AddScoped<IBillingDb>(sp => sp.GetRequiredService<BillingDbContext>());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretGenerator, SecretGenerator>();
        services.AddSingleton<INotificationSender, OutboxNotificationSender>();
        services.AddSingleton<SimulatedPaymentGateway>();
        services.AddSingleton<LiqPayState>();
        services.AddSingleton(sp => new LiqPayApi(new HttpClient { Timeout = TimeSpan.FromSeconds(15) },
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LiqPayOptions>>()));
        services.AddSingleton<LiqPayGateway>();
        // Картки й гаманці: LiqPay (sandbox), якщо задано Payments:Provider=LiqPay і ключі; інакше симулятор.
        services.AddSingleton<IPaymentGateway, RoutingPaymentGateway>();
        services.AddScoped<LiqPayCallbackProcessor>();
        services.AddSingleton<IPdfRenderer, QuestPdfRenderer>();
        services.AddSingleton<NotificationTemplates>();

        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<MonitoringService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<NotificationCenter>();
        services.AddScoped<SettingsService>();
        services.AddScoped<AuthService>();
        services.AddScoped<ProfileService>();
        services.AddScoped<PrivacyService>();
        services.AddScoped<ChargingRulesService>();
        services.AddScoped<BonusService>();
        services.AddScoped<LedgerService>();
        services.AddScoped<TariffService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<CryptoPaymentService>();
        services.AddScoped<BillingService>();
        services.AddScoped<SpendingService>();
        services.AddScoped<RecommendationService>();
        services.AddScoped<SupportService>();
        services.AddScoped<AdminService>();
        return services;
    }
}

public static class WebPushRegistration
{
    /// <summary>Web Push (VAPID + aes128gcm). Ключі — з конфігурації або згенеровані й збережені в БД.</summary>
    public static IServiceCollection AddWebPush(this IServiceCollection services, WebPushOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<VapidKeyStore>();
        services.AddSingleton<IWebPushClient>(sp => new VapidWebPushClient(
            sp.GetRequiredService<VapidKeyStore>(), options,
            new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<WebPushService>();
        return services;
    }
}
