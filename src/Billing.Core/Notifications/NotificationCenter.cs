using Billing.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Notifications;

/// <summary>Центр сповіщень у веб-кабінеті та журнал відправлених повідомлень.</summary>
public sealed class NotificationCenter(IBillingDb db, TimeProvider clock)
{
    public Task<List<Notification>> ListAsync(int userId, int take = 100, CancellationToken ct = default) =>
        db.Notifications.Where(n => n.UserId == userId && n.Channel == NotificationChannel.InApp)
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(take).ToListAsync(ct);

    public Task<int> UnreadCountAsync(int userId, CancellationToken ct = default) =>
        db.Notifications.CountAsync(n => n.UserId == userId && n.Channel == NotificationChannel.InApp && n.ReadAt == null, ct);

    public async Task MarkAllReadAsync(int userId, CancellationToken ct = default)
    {
        var now = clock.Now();
        foreach (var n in await db.Notifications.Where(n => n.UserId == userId && n.ReadAt == null).ToListAsync(ct))
            n.ReadAt = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Журнал SMS/Push/e-mail, переданих адаптеру доставки (для симулятора та підтримки).</summary>
    public Task<List<Notification>> OutboxAsync(string? recipient = null, int take = 50, CancellationToken ct = default)
    {
        var q = db.Notifications.Where(n => n.Channel != NotificationChannel.InApp);
        if (!string.IsNullOrWhiteSpace(recipient)) q = q.Where(n => n.Recipient == recipient);
        return q.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(take).ToListAsync(ct);
    }
}
