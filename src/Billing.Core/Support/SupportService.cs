using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Support;

public sealed record SubscriberHit(int Id, string Phone, string Name, string? Tariff, decimal Balance, bool IsBlocked);

public sealed record CardEvent(DateTime At, string Kind, string Text, string? Status);

/// <summary>
/// Картка абонента для підтримки — лише whitelisted-поля (FR 4.1.2, 4.1.4, NFR-S-3):
/// без хешу пароля, штампів безпеки, токенів квитанцій і даних карток.
/// </summary>
public sealed record SubscriberCard(
    int Id, string Phone, string Name, string? Email, SubscriberCategory Category, string Language, bool IsBlocked,
    DateTime CreatedAt, DateTime? LastLoginAt, decimal Balance, decimal BonusBalance,
    string? TariffName, DateTime? TariffEndAt, bool? AutoRenew, Remaining Remaining, LimitInfo Limit,
    IReadOnlyList<FinancialTransaction> Payments, IReadOnlyList<Invoice> Invoices, IReadOnlyList<UsageRecord> Usage,
    IReadOnlyList<Ticket> Tickets, IReadOnlyList<CardEvent> Events);

public sealed record FaqItem(string Question, string Answer);

/// <summary>Технічна підтримка: пошук абонента, картка, тікети, ескалація (FR 4.1.x, 4.2.x).</summary>
public sealed class SupportService(
    IBillingDb db,
    BillingService billing,
    BonusService bonuses,
    NotificationService notifications,
    IAuditLog audit,
    TimeProvider clock)
{
    public async Task<List<SubscriberHit>> SearchAsync(string? query, CancellationToken ct = default)
    {
        query = (query ?? "").Trim();
        if (query.Length < 2) return [];
        var digits = new string(query.Where(char.IsDigit).ToArray());
        var q = db.Users.Where(u => u.Role == UserRole.Subscriber);
        List<User> users;
        if (digits.Length >= 3 && query.All(c => char.IsDigit(c) || c is '+' or ' ' or '-' or '(' or ')'))
            users = await q.Where(u => u.Phone.Contains(digits)).OrderBy(u => u.Phone).Take(20).ToListAsync(ct);
        else
            // SQLite lower() не працює з кирилицею — фільтруємо імена на стороні застосунку.
            users = (await q.ToListAsync(ct))
                .Where(u => u.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                            || (u.Email ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(u => u.Name).Take(20).ToList();
        var ids = users.Select(u => u.Id).ToList();
        var tariffs = await db.Subscriptions.Where(s => ids.Contains(s.UserId) && s.Status == SubscriptionStatus.Active)
            .ToDictionaryAsync(s => s.UserId, s => s.TariffName, ct);
        return users.Select(u => new SubscriberHit(u.Id, u.Phone, u.Name, tariffs.GetValueOrDefault(u.Id), u.Balance, u.IsBlocked)).ToList();
    }

    public async Task<SubscriberCard> GetCardAsync(int subscriberId, Actor actor, CancellationToken ct = default)
    {
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == subscriberId && x.Role == UserRole.Subscriber, ct)
                ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var overview = await billing.OverviewAsync(u.Id, ct);
        var payments = await db.Transactions.Where(t => t.UserId == u.Id).OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(20).ToListAsync(ct);
        var invoices = await db.Invoices.Where(i => i.UserId == u.Id).OrderByDescending(i => i.CreatedAt).Take(10).ToListAsync(ct);
        var usage = await db.Usage.Where(x => x.UserId == u.Id).OrderByDescending(x => x.OccurredAt).Take(15).ToListAsync(ct);
        var tickets = await db.Tickets.Where(t => t.SubscriberId == u.Id).OrderByDescending(t => t.CreatedAt).Take(10).ToListAsync(ct);
        var events = await EventsAsync(u.Id, ct);
        audit.Record(actor, AuditActions.SupportCardViewed, nameof(User), u.Id);
        await db.SaveChangesAsync(ct);
        return new SubscriberCard(u.Id, u.Phone, u.Name, u.Email, u.Category, u.Language, u.IsBlocked, u.CreatedAt, u.LastLoginAt,
            u.Balance, await bonuses.AvailableAsync(u.Id, ct), overview.Active?.TariffName, overview.Active?.EndAt, overview.Active?.AutoRenew,
            overview.Remaining, overview.Limit, payments, invoices, usage, tickets, events);
    }

    /// <summary>Журнал подій картки: платіжні статуси, зміни тарифу, сповіщення (FR 4.1.3).</summary>
    public async Task<List<CardEvent>> EventsAsync(int userId, CancellationToken ct = default)
    {
        var attempts = await db.PaymentAttempts.Where(a => db.Invoices.Any(i => i.Id == a.InvoiceId && i.UserId == userId))
            .OrderByDescending(a => a.CreatedAt).Take(30).ToListAsync(ct);
        var subs = await db.Subscriptions.Where(s => s.UserId == userId).OrderByDescending(s => s.CreatedAt).Take(30).ToListAsync(ct);
        var notes = await db.Notifications.Where(n => n.UserId == userId && n.Channel == NotificationChannel.InApp)
            .OrderByDescending(n => n.CreatedAt).Take(30).ToListAsync(ct);
        return attempts.Select(a => new CardEvent(a.CompletedAt ?? a.CreatedAt, "payment",
                    $"Оплата #{a.Id} · {PaymentService.ChannelName(a.Channel)}{(a.Error is null ? "" : $" · {a.Error}")}", a.Status.ToString()))
            .Concat(subs.Select(s => new CardEvent(s.StartAt ?? s.CreatedAt, "tariff",
                $"{s.TariffName} v{s.TariffVersion}{(s.EndAt is null ? "" : $" · до {s.EndAt:dd.MM.yyyy}")}", s.Status.ToString())))
            .Concat(notes.Select(n => new CardEvent(n.CreatedAt, "notification", $"{n.Title}: {n.Body}", null)))
            .OrderByDescending(e => e.At).Take(60).ToList();
    }

    public static IReadOnlyList<FaqItem> Faq(TicketType type) => type switch
    {
        TicketType.Billing =>
        [
            new("Звідки списано кошти?", "Відкрийте «Баланс» → історія операцій: для кожного списання показано частини з бонусів і з основного рахунку."),
            new("Поповнення не зараховано", "Перевірте статус інвойсу в розділі «Баланс». Платіж через термінал зараховується після підтвердження терміналу."),
        ],
        TicketType.Tariff =>
        [
            new("Як змінити тариф?", "«Тарифи» → «Перейти на цей тариф». Можна одразу або з наступного періоду."),
            new("Не спрацювало автопродовження", "Автопродовження потребує достатніх коштів або бонусів на дату завершення періоду."),
        ],
        TicketType.Technical =>
        [
            new("Інтернет заблоковано", "Перевірте місячний ліміт у розділі «Споживання» — після 100 % споживання блокується."),
        ],
        _ => [new("Як зв'язатися з оператором?", "Створіть звернення — оператор відповість у коментарях до нього.")],
    };

    // ---------- Тікети ----------

    public async Task<Ticket> CreateTicketAsync(int subscriberId, TicketType type, string subject, string description, Actor actor, CancellationToken ct = default)
    {
        subject = (subject ?? "").Trim();
        description = (description ?? "").Trim();
        if (subject.Length is < 3 or > 150) throw new ValidationException(ErrorCodes.InvalidTicket, "Тема: 3–150 символів.");
        if (description.Length is < 5 or > 4000) throw new ValidationException(ErrorCodes.InvalidTicket, "Опис: 5–4000 символів.");
        if (actor.Role == UserRole.Subscriber && actor.UserId != subscriberId)
            throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var subscriber = await db.Users.FirstOrDefaultAsync(u => u.Id == subscriberId && u.Role == UserRole.Subscriber, ct)
                         ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var now = clock.Now();
        var ticket = new Ticket
        {
            SubscriberId = subscriber.Id, CreatedById = actor.UserId ?? subscriber.Id, Type = type, Subject = subject,
            Description = description, Status = TicketStatus.New, Level = 1, CreatedAt = now, UpdatedAt = now,
            AssigneeId = actor.IsSupport ? actor.UserId : null,
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);
        audit.Record(actor, AuditActions.TicketCreated, nameof(Ticket), ticket.Id, $"{type}: {subject}");
        await notifications.NotifyAsync(subscriber, NotificationTypes.TicketCreated,
            new Dictionary<string, object?> { ["ticket"] = ticket.Id, ["subject"] = subject }, ct);
        await db.SaveChangesAsync(ct);
        return ticket;
    }

    public async Task<List<Ticket>> ListAsync(TicketStatus? status = null, int? level = null, int? subscriberId = null, bool openOnly = false, CancellationToken ct = default)
    {
        var q = db.Tickets.AsQueryable();
        if (status is not null) q = q.Where(t => t.Status == status);
        if (level is not null) q = q.Where(t => t.Level == level);
        if (subscriberId is not null) q = q.Where(t => t.SubscriberId == subscriberId);
        if (openOnly) q = q.Where(t => t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Rejected);
        return await q.OrderBy(t => t.Status == TicketStatus.Resolved || t.Status == TicketStatus.Rejected)
            .ThenByDescending(t => t.UpdatedAt).Take(200).ToListAsync(ct);
    }

    /// <summary>Тікет з коментарями. Абонент бачить лише свої тікети й без внутрішніх коментарів.</summary>
    public async Task<Ticket> GetAsync(int ticketId, Actor actor, CancellationToken ct = default)
    {
        var t = await db.Tickets.Include(x => x.Comments).FirstOrDefaultAsync(x => x.Id == ticketId, ct)
                ?? throw new NotFoundException(ErrorCodes.TicketNotFound, "Звернення не знайдено.");
        if (actor.Role == UserRole.Subscriber)
        {
            if (t.SubscriberId != actor.UserId) throw new NotFoundException(ErrorCodes.TicketNotFound, "Звернення не знайдено.");
            t.Comments = t.Comments.Where(c => !c.IsInternal).ToList();
        }
        t.Comments = t.Comments.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToList();
        return t;
    }

    public async Task AddCommentAsync(int ticketId, string text, bool isInternal, Actor actor, CancellationToken ct = default)
    {
        text = (text ?? "").Trim();
        if (text.Length is < 1 or > 4000) throw new ValidationException(ErrorCodes.InvalidTicket, "Коментар: 1–4000 символів.");
        var t = await GetAsync(ticketId, actor, ct);
        if (actor.Role == UserRole.Subscriber) isInternal = false;
        var now = clock.Now();
        db.TicketComments.Add(new TicketComment
        {
            TicketId = t.Id, AuthorId = actor.UserId, AuthorName = actor.Name, Text = text, IsInternal = isInternal, CreatedAt = now,
        });
        t.UpdatedAt = now;
        if (actor.Role == UserRole.Subscriber && t.IsClosed) { t.Status = TicketStatus.InProgress; t.ResolvedAt = null; }
        audit.Record(actor, AuditActions.TicketCommented, nameof(Ticket), t.Id, isInternal ? "internal" : "public");
        await db.SaveChangesAsync(ct);
    }

    public async Task TakeAsync(int ticketId, Actor actor, CancellationToken ct = default)
    {
        var t = await GetAsync(ticketId, actor, ct);
        t.AssigneeId = actor.UserId;
        if (t.Status == TicketStatus.New) t.Status = TicketStatus.InProgress;
        t.UpdatedAt = clock.Now();
        audit.Record(actor, AuditActions.TicketStatusChanged, nameof(Ticket), t.Id, $"взято в роботу → {t.Status}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ескалація на другий рівень — адміністратору (FR 4.2.3).</summary>
    public async Task EscalateAsync(int ticketId, string comment, Actor actor, CancellationToken ct = default)
    {
        var t = await GetAsync(ticketId, actor, ct);
        if (t.IsClosed) throw new BillingException(ErrorCodes.InvalidTicket, "Закрите звернення не можна ескалювати.");
        if (string.IsNullOrWhiteSpace(comment)) throw new ValidationException(ErrorCodes.InvalidTicket, "Опишіть причину ескалації.");
        var now = clock.Now();
        t.Status = TicketStatus.Escalated;
        t.Level = 2;
        t.AssigneeId = null;
        t.UpdatedAt = now;
        db.TicketComments.Add(new TicketComment
        {
            TicketId = t.Id, AuthorId = actor.UserId, AuthorName = actor.Name, Text = $"Ескалація: {comment.Trim()}", IsInternal = true, CreatedAt = now,
        });
        foreach (var admin in await db.Users.Where(u => u.Role == UserRole.Admin).ToListAsync(ct))
            db.Notifications.Add(new Notification
            {
                UserId = admin.Id, Channel = NotificationChannel.InApp, Type = "ticket_escalated",
                Title = $"Ескальовано звернення №{t.Id}", Body = t.Subject, CreatedAt = now,
            });
        audit.Record(actor, AuditActions.TicketEscalated, nameof(Ticket), t.Id, comment.Trim());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Зміна статусу; при вирішенні абонент отримує сповіщення (FR 4.2.4).</summary>
    public async Task ChangeStatusAsync(int ticketId, TicketStatus status, string? resolution, Actor actor, CancellationToken ct = default)
    {
        if (actor.Role == UserRole.Subscriber) throw new BillingException(ErrorCodes.InvalidTicket, "Недостатньо прав.");
        var t = await GetAsync(ticketId, actor, ct);
        if (status is TicketStatus.Resolved or TicketStatus.Rejected && string.IsNullOrWhiteSpace(resolution))
            throw new ValidationException(ErrorCodes.InvalidTicket, "Вкажіть результат розгляду.");
        if (status == TicketStatus.Escalated)
            throw new ValidationException(ErrorCodes.InvalidTicket, "Для ескалації використовуйте окрему дію.");
        var old = t.Status;
        var now = clock.Now();
        t.Status = status;
        t.UpdatedAt = now;
        if (status is TicketStatus.Resolved or TicketStatus.Rejected)
        {
            t.Resolution = resolution!.Trim();
            t.ResolvedAt = now;
            db.TicketComments.Add(new TicketComment
            {
                TicketId = t.Id, AuthorId = actor.UserId, AuthorName = actor.Name, Text = t.Resolution, IsInternal = false, CreatedAt = now,
            });
            var subscriber = await db.Users.FirstAsync(u => u.Id == t.SubscriberId, ct);
            await notifications.NotifyAsync(subscriber, NotificationTypes.TicketResolved,
                new Dictionary<string, object?> { ["ticket"] = t.Id, ["subject"] = t.Subject, ["resolution"] = t.Resolution }, ct);
        }
        audit.Record(actor, AuditActions.TicketStatusChanged, nameof(Ticket), t.Id, $"{old} → {status}");
        await db.SaveChangesAsync(ct);
    }
}
