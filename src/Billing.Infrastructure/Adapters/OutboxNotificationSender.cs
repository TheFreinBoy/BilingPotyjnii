using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Billing.Infrastructure.Adapters;

/// <summary>
/// Адаптер SMS/Push-провайдера для навчального середовища: замість реальної відправки
/// повідомлення записуються в журнал (outbox), який видно на сторінці «SMS-шлюз (симулятор)».
/// Пише через окремий DbContext — як незалежний зовнішній сервіс, що не залежить від транзакції білінгу.
/// </summary>
public sealed class OutboxNotificationSender(IServiceScopeFactory scopes, TimeProvider clock, ILogger<OutboxNotificationSender> log)
    : INotificationSender
{
    public async Task SendAsync(OutgoingMessage message, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BillingDbContext>();
        db.Notifications.Add(new Notification
        {
            UserId = message.UserId, Recipient = message.Recipient, Channel = message.Channel,
            Type = "outbox", Title = message.Title, Body = message.Body, CreatedAt = clock.Now(),
        });
        await db.SaveChangesAsync(ct);
        log.LogInformation("{Channel} → {Recipient}: {Title}", message.Channel, message.Recipient, message.Title);
    }
}
