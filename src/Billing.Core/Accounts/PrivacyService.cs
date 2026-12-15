using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Accounts;

/// <summary>
/// Права абонента щодо персональних даних (NFR-S-3, GDPR ст. 15, 17, 20):
/// вивантаження власних даних у машиночитному вигляді та видалення акаунта з анонімізацією.
/// </summary>
public sealed class PrivacyService(IBillingDb db, IAuditLog audit, TimeProvider clock)
{
    public const string DeletedName = "Видалений абонент";
    /// <summary>Слова, які абонент має ввести для підтвердження видалення (будь-яке, без урахування регістру).</summary>
    public static readonly string[] ConfirmationWords = ["ВИДАЛИТИ", "DELETE"];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        // Кирилиця лишається читабельною у файлі; файл віддається як вкладення, а не вставляється в HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Збирає всі дані абонента. Хеші паролів/кодів і дані інших користувачів не потрапляють у вивантаження.</summary>
    public async Task<PrivacyExport> ExportAsync(int userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Користувача не знайдено.");

        var profile = new ExportProfile(user.Id, user.Phone, user.Name, user.Email, user.Language, user.Role.ToString(),
            user.Category.ToString(), user.BirthDate, user.Balance, user.IsBlocked, user.CreatedAt, user.LastLoginAt);

        var subscriptions = await db.Subscriptions.AsNoTracking().Where(s => s.UserId == userId).OrderBy(s => s.Id)
            .Select(s => new ExportSubscription(s.Id, s.TariffName, s.TariffVersion, s.Price, s.Status.ToString(), s.AutoRenew, s.CreatedAt, s.StartAt, s.EndAt))
            .ToListAsync(ct);
        var transactions = await db.Transactions.AsNoTracking().Where(t => t.UserId == userId).OrderBy(t => t.Id)
            .Select(t => new ExportTransaction(t.Id, t.Type.ToString(), t.Channel.HasValue ? t.Channel.Value.ToString() : null,
                t.Amount, t.MoneyAmount, t.BonusAmount, t.BalanceAfter, t.Status.ToString(), t.Description, t.CreatedAt))
            .ToListAsync(ct);
        var invoices = await db.Invoices.AsNoTracking().Where(i => i.UserId == userId).OrderBy(i => i.Id)
            .Select(i => new ExportInvoice(i.Number, i.Purpose.ToString(), i.Amount, i.Status.ToString(), i.Description, i.CreatedAt, i.PaidAt))
            .ToListAsync(ct);
        var bonuses = await db.BonusEntries.AsNoTracking().Where(b => b.UserId == userId).OrderBy(b => b.Id)
            .Select(b => new ExportBonus(b.Id, b.Type.ToString(), b.Amount, b.Remaining, b.Status.ToString(), b.Note, b.CreatedAt, b.ExpiresAt))
            .ToListAsync(ct);
        var bonusMovements = await db.BonusMovements.AsNoTracking().Where(m => m.UserId == userId).OrderBy(m => m.Id)
            .Select(m => new ExportBonusMovement(m.Delta, m.Reason.ToString(), m.Description, m.CreatedAt))
            .ToListAsync(ct);
        var usage = await db.Usage.AsNoTracking().Where(u => u.UserId == userId).OrderBy(u => u.Id)
            .Select(u => new ExportUsage(u.Kind.ToString(), u.Amount, u.FromPackages, u.MoneyCharged, u.Source.ToString(), u.Details, u.OccurredAt))
            .ToListAsync(ct);
        var notifications = await db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.Id)
            .Select(n => new ExportNotification(n.Channel.ToString(), n.Type, n.Title, n.Body, n.CreatedAt, n.ReadAt))
            .ToListAsync(ct);
        var ticketRows = await db.Tickets.AsNoTracking().Where(t => t.SubscriberId == userId).OrderBy(t => t.Id)
            .Select(t => new { t.Id, t.Type, t.Subject, t.Description, t.Status, t.Resolution, t.CreatedAt, t.ResolvedAt })
            .ToListAsync(ct);
        var ticketIds = ticketRows.Select(t => t.Id).ToList();
        // Внутрішні нотатки персоналу не є даними абонента й не вивантажуються.
        var comments = await db.TicketComments.AsNoTracking().Where(c => ticketIds.Contains(c.TicketId) && !c.IsInternal)
            .OrderBy(c => c.Id).ToListAsync(ct);
        var tickets = ticketRows.Select(t => new ExportTicket(t.Id, t.Type.ToString(), t.Subject, t.Description, t.Status.ToString(),
                t.Resolution, t.CreatedAt, t.ResolvedAt,
                comments.Where(c => c.TicketId == t.Id).Select(c => new ExportComment(c.AuthorName, c.Text, c.CreatedAt)).ToList()))
            .ToList();

        audit.Record(new Actor(user.Id, $"{user.Name} ({user.Phone})", user.Role), AuditActions.DataExported, nameof(User), user.Id);
        await db.SaveChangesAsync(ct);

        return new PrivacyExport(clock.Now(), profile, subscriptions, transactions, invoices, bonuses, bonusMovements,
            usage, notifications, tickets);
    }

    /// <summary>JSON у UTF-8 з відступами — вміст файлу для завантаження.</summary>
    public static byte[] ToJson(PrivacyExport export) => JsonSerializer.SerializeToUtf8Bytes(export, Json);

    /// <summary>
    /// Видалення акаунта: анонімізує персональні дані, скасовує підписки, видаляє коди та сповіщення,
    /// блокує вхід. Фінансові операції, рахунки й журнал аудиту зберігаються (вимога бухгалтерського обліку),
    /// але більше не пов'язані з ім'ям, e-mail чи номером абонента.
    /// Номер замінюється на зарезервований <see cref="PhoneNumber.DeletedPlaceholder"/> (+38000XXXXXXX, де X — id).
    /// </summary>
    public async Task DeleteAccountAsync(int userId, string? currentPassword, string? confirmation, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Користувача не знайдено.");
        if (user.Role != UserRole.Subscriber)
            throw new BillingException(ErrorCodes.DeletionNotAllowed, "Облікові записи персоналу видаляє адміністратор.");
        if (string.IsNullOrEmpty(currentPassword) || !PasswordHasher.Verify(currentPassword, user.PasswordHash))
            throw new BillingException(ErrorCodes.InvalidCredentials, "Поточний пароль невірний.");
        var typed = (confirmation ?? "").Trim();
        if (!ConfirmationWords.Any(w => string.Equals(w, typed, StringComparison.OrdinalIgnoreCase)))
            throw new ValidationException(ErrorCodes.ConfirmationRequired, "Введіть слово ВИДАЛИТИ для підтвердження.");

        var now = clock.Now();
        var oldPhone = user.Phone;
        var oldEmail = user.Email;

        foreach (var s in await db.Subscriptions.Where(s => s.UserId == userId &&
                     (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Scheduled || s.Status == SubscriptionStatus.PendingPayment))
                     .ToListAsync(ct))
        {
            s.Status = SubscriptionStatus.Cancelled;
            s.AutoRenew = false;
            if (s.EndAt is null || s.EndAt > now) s.EndAt = now;
        }

        db.OtpCodes.RemoveRange(await db.OtpCodes.Where(o => o.Phone == oldPhone || (oldEmail != null && o.Phone == oldEmail)).ToListAsync(ct));
        db.Notifications.RemoveRange(await db.Notifications
            .Where(n => n.UserId == userId || n.Recipient == oldPhone || (oldEmail != null && n.Recipient == oldEmail)).ToListAsync(ct));
        db.PushSubscriptions.RemoveRange(await db.PushSubscriptions.Where(s => s.UserId == userId).ToListAsync(ct));
        foreach (var c in await db.TicketComments.Where(c => c.AuthorId == userId).ToListAsync(ct))
            c.AuthorName = DeletedName;

        user.Name = DeletedName;
        user.Email = null;
        user.BirthDate = null;
        user.Phone = PhoneNumber.DeletedPlaceholder(user.Id);
        user.PasswordHash = PasswordHasher.Hash(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        user.IsBlocked = true;
        user.SecurityStamp = Guid.NewGuid().ToString("N");

        audit.Record(new Actor(user.Id, $"{DeletedName} #{user.Id}", user.Role), AuditActions.AccountDeleted, nameof(User), user.Id,
            "персональні дані анонімізовано; фінансові операції збережено");
        await db.SaveChangesAsync(ct);
    }
}

public sealed record PrivacyExport(
    DateTime ExportedAt,
    ExportProfile Profile,
    IReadOnlyList<ExportSubscription> Subscriptions,
    IReadOnlyList<ExportTransaction> Transactions,
    IReadOnlyList<ExportInvoice> Invoices,
    IReadOnlyList<ExportBonus> Bonuses,
    IReadOnlyList<ExportBonusMovement> BonusMovements,
    IReadOnlyList<ExportUsage> Usage,
    IReadOnlyList<ExportNotification> Notifications,
    IReadOnlyList<ExportTicket> Tickets);

public sealed record ExportProfile(int Id, string Phone, string Name, string? Email, string Language, string Role, string Category,
    DateOnly? BirthDate, decimal Balance, bool IsBlocked, DateTime CreatedAt, DateTime? LastLoginAt);
public sealed record ExportSubscription(int Id, string Tariff, int TariffVersion, decimal Price, string Status, bool AutoRenew,
    DateTime CreatedAt, DateTime? StartAt, DateTime? EndAt);
public sealed record ExportTransaction(int Id, string Type, string? Channel, decimal Amount, decimal MoneyAmount, decimal BonusAmount,
    decimal BalanceAfter, string Status, string Description, DateTime CreatedAt);
public sealed record ExportInvoice(string Number, string Purpose, decimal Amount, string Status, string Description, DateTime CreatedAt, DateTime? PaidAt);
public sealed record ExportBonus(int Id, string Type, decimal Amount, decimal Remaining, string Status, string Note, DateTime CreatedAt, DateTime ExpiresAt);
public sealed record ExportBonusMovement(decimal Delta, string Reason, string Description, DateTime CreatedAt);
public sealed record ExportUsage(string Kind, int Amount, int FromPackages, decimal MoneyCharged, string Source, string Details, DateTime OccurredAt);
public sealed record ExportNotification(string Channel, string Type, string Title, string Body, DateTime CreatedAt, DateTime? ReadAt);
public sealed record ExportTicket(int Id, string Type, string Subject, string Description, string Status, string? Resolution,
    DateTime CreatedAt, DateTime? ResolvedAt, IReadOnlyList<ExportComment> Comments);
public sealed record ExportComment(string Author, string Text, DateTime CreatedAt);
