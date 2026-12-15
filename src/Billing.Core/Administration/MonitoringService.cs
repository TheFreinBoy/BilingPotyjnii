using Billing.Core.Accounts;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Administration;

/// <summary>
/// Фіксує події моніторингу та сповіщає адміністраторів про критичні збої (FR 1.3.5, Spec #26).
/// </summary>
public sealed class MonitoringService(IBillingDb db, INotificationSender sender, TimeProvider clock)
{
    /// <summary>Додає подію до поточної одиниці роботи (зберігається разом з операцією).</summary>
    public MonitoringEvent Track(Severity severity, string source, string message, string details = "")
    {
        var ev = new MonitoringEvent
        {
            At = clock.Now(), Severity = severity, Source = source, Message = message,
            Details = details.Length > 4000 ? details[..4000] : details,
        };
        db.MonitoringEvents.Add(ev);
        return ev;
    }

    /// <summary>Фіксує подію одразу та надсилає алерт адміністраторам (для Warning/Critical).</summary>
    public async Task<MonitoringEvent> RaiseAsync(Severity severity, string source, string message, string details = "", CancellationToken ct = default)
    {
        var ev = Track(severity, source, message, details);
        if (severity >= Severity.Warning)
        {
            var admins = await db.Users.Where(u => u.Role == UserRole.Admin && !u.IsBlocked).ToListAsync(ct);
            foreach (var admin in admins)
            {
                db.Notifications.Add(new Notification
                {
                    UserId = admin.Id, Channel = NotificationChannel.InApp, Type = "alert",
                    Title = $"[{severity}] {source}", Body = message, CreatedAt = clock.Now(),
                });
                var recipient = admin.Email ?? admin.Phone;
                await sender.SendAsync(new OutgoingMessage(admin.Email is null ? NotificationChannel.Sms : NotificationChannel.Email,
                    recipient, admin.Id, $"Алерт білінгу: {source}", message), ct);
            }
        }
        await db.SaveChangesAsync(ct);
        return ev;
    }

    public async Task AcknowledgeAsync(int eventId, Actor actor, IAuditLog audit, CancellationToken ct = default)
    {
        var ev = await db.MonitoringEvents.FindAsync([eventId], ct)
                 ?? throw new NotFoundException("EVENT_NOT_FOUND", "Подію не знайдено.");
        if (ev.AcknowledgedAt is not null) return;
        ev.AcknowledgedAt = clock.Now();
        ev.AcknowledgedBy = actor.Name;
        audit.Record(actor, AuditActions.AlertAcknowledged, nameof(MonitoringEvent), ev.Id, ev.Message);
        await db.SaveChangesAsync(ct);
    }
}
