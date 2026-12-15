using Billing.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Notifications;

public sealed record PushFeed(int LastId, int Unread, IReadOnlyList<Notification> Items);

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

    /// <summary>
    /// Стрічка push-повідомлень абонента для браузера: записи каналу Push з Id більшим за afterId.
    /// Без afterId повертає лише останній Id — щоб при першому відкритті не показувати старі сповіщення.
    /// </summary>
    public async Task<PushFeed> PushFeedAsync(int userId, int? afterId, int take = 20, CancellationToken ct = default)
    {
        var q = db.Notifications.Where(n => n.UserId == userId && n.Channel == NotificationChannel.Push);
        var lastId = await q.MaxAsync(n => (int?)n.Id, ct) ?? 0;
        var items = afterId is null
            ? []
            : await q.Where(n => n.Id > afterId).OrderBy(n => n.Id).Take(take).ToListAsync(ct);
        return new PushFeed(lastId, await UnreadCountAsync(userId, ct), items);
    }

    /// <summary>Налаштування каналів доставки (SMS / Push). Запис у центрі сповіщень створюється завжди.</summary>
    public async Task SetPreferencesAsync(int userId, bool sms, bool push, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        user.SmsEnabled = sms;
        user.PushEnabled = push;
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
