using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Bonuses;

public sealed record BonusTypeBalance(BonusType Type, decimal Amount, DateTime? NearestExpiry);

public sealed record BonusSummary(
    decimal Available,
    IReadOnlyList<BonusTypeBalance> ByType,
    IReadOnlyList<BonusEntry> ActiveEntries,
    IReadOnlyList<BonusMovement> History,
    decimal ExpiringSoon);

/// <summary>Система лояльності: нарахування, списання, обмін та каскадне скасування бонусів.</summary>
public sealed class BonusService(IBillingDb db, NotificationService notifications, IAuditLog audit, TimeProvider clock)
{
    public async Task<decimal> AvailableAsync(int userId, CancellationToken ct = default)
    {
        var now = clock.Now();
        var entries = await db.BonusEntries.Where(e => e.UserId == userId && e.Status == BonusStatus.Active && e.Remaining > 0).ToListAsync(ct);
        return BonusPolicy.Available(entries, now);
    }

    public async Task<BonusSummary> GetSummaryAsync(int userId, CancellationToken ct = default)
    {
        var now = clock.Now();
        var entries = await db.BonusEntries.Where(e => e.UserId == userId).ToListAsync(ct);
        var active = entries.Where(e => e.IsAvailable(now)).OrderBy(e => e.ExpiresAt).ToList();
        var byType = Enum.GetValues<BonusType>()
            .Select(t => new BonusTypeBalance(t, active.Where(e => e.Type == t).Sum(e => e.Remaining),
                active.Where(e => e.Type == t).Select(e => (DateTime?)e.ExpiresAt).Min()))
            .ToList();
        var history = await db.BonusMovements.Where(m => m.UserId == userId)
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(100).ToListAsync(ct);
        var soon = active.Where(e => e.ExpiresAt <= now.AddDays(7)).Sum(e => e.Remaining);
        return new BonusSummary(active.Sum(e => e.Remaining), byType, active, history, soon);
    }

    /// <summary>Нарахування кешбеку за поповнення (FR 2.6.2). Зберігається викликачем разом з транзакцією.</summary>
    public async Task<BonusEntry?> AccrueForTopUpAsync(User user, FinancialTransaction topUp, CancellationToken ct = default)
    {
        var promotions = await db.BonusPromotions.Where(p => p.IsActive).ToListAsync(ct);
        var (promotion, points) = BonusPolicy.CalculateAccrual(topUp.Amount, promotions);
        if (promotion is null) return null;
        var now = clock.Now();
        var entry = new BonusEntry
        {
            UserId = user.Id, Type = BonusType.Cashback, Amount = points, Remaining = points, Status = BonusStatus.Active,
            CreatedAt = now, ExpiresAt = now.AddDays(promotion.ValidDays), SourceTransaction = topUp,
            Note = promotion.Name,
        };
        db.BonusEntries.Add(entry);
        db.BonusMovements.Add(new BonusMovement
        {
            UserId = user.Id, BonusEntry = entry, Delta = points, Reason = BonusMovementReason.Accrual,
            RelatedTransaction = topUp, Description = $"Кешбек {promotion.Percent:0.##}% · {promotion.Name}", CreatedAt = now,
        });
        audit.Record(Actor.System("loyalty"), AuditActions.BonusAccrued, nameof(BonusEntry), null, $"user {user.Id}: +{points}");
        await notifications.NotifyAsync(user, NotificationTypes.BonusAccrued,
            new Dictionary<string, object?> { ["points"] = points.ToString("0.##"), ["promotion"] = promotion.Name, ["until"] = entry.ExpiresAt }, ct);
        return entry;
    }

    /// <summary>Нарахування бонусів довільного типу (промокоди, акції).</summary>
    public BonusEntry Grant(User user, BonusType type, decimal points, int validDays, string note, FinancialTransaction? source = null)
    {
        var now = clock.Now();
        var entry = new BonusEntry
        {
            UserId = user.Id, Type = type, Amount = points, Remaining = points, Status = BonusStatus.Active,
            CreatedAt = now, ExpiresAt = now.AddDays(validDays), SourceTransaction = source, Note = note,
        };
        db.BonusEntries.Add(entry);
        db.BonusMovements.Add(new BonusMovement
        {
            UserId = user.Id, BonusEntry = entry, Delta = points, Reason = BonusMovementReason.Accrual,
            RelatedTransaction = source, Description = note, CreatedAt = now,
        });
        return entry;
    }

    /// <summary>Списує бонуси (FIFO за строком дії). Не зберігає — виконується в межах операції викликача.</summary>
    public async Task SpendAsync(int userId, decimal amount, BonusMovementReason reason, string description,
        FinancialTransaction? related, CancellationToken ct = default)
    {
        if (amount <= 0) return;
        var now = clock.Now();
        var entries = await db.BonusEntries.Where(e => e.UserId == userId && e.Status == BonusStatus.Active && e.Remaining > 0).ToListAsync(ct);
        var allocations = BonusPolicy.Allocate(entries, amount, now);
        foreach (var a in allocations)
        {
            var entry = entries.First(e => e.Id == a.EntryId);
            entry.Remaining -= a.Amount;
            db.BonusMovements.Add(new BonusMovement
            {
                UserId = userId, BonusEntryId = entry.Id, Delta = -a.Amount, Reason = reason,
                RelatedTransaction = related, Description = description, CreatedAt = now,
            });
        }
    }

    /// <summary>Обмін балів на пакет послуг (FR 2.6.3, Spec #15).</summary>
    public async Task<ServicePackage> ExchangeAsync(int userId, int offerId, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var offer = await db.BonusExchangeOffers.FirstOrDefaultAsync(o => o.Id == offerId && o.IsActive, ct)
                    ?? throw new NotFoundException(ErrorCodes.OfferNotFound, "Пропозицію обміну не знайдено.");
        var available = await AvailableAsync(userId, ct);
        if (available < offer.CostPoints)
            throw new BillingException(ErrorCodes.InsufficientBonuses,
                $"Недостатньо бонусів: потрібно {offer.CostPoints:0.##}, доступно {available:0.##}.");

        await SpendAsync(userId, offer.CostPoints, BonusMovementReason.Exchange, $"Обмін: {offer.Name}", null, ct);
        var now = clock.Now();
        var package = new ServicePackage
        {
            UserId = userId, Name = offer.Name, Kind = offer.PackageKind, Source = PackageSource.Bonus,
            Total = offer.PackageAmount, Remaining = offer.PackageAmount, CreatedAt = now, ExpiresAt = now.AddDays(offer.ValidDays),
        };
        db.Packages.Add(package);
        audit.Record(Actor.Of(user), AuditActions.BonusExchanged, nameof(BonusExchangeOffer), offer.Id, $"-{offer.CostPoints} → {offer.Name}");
        await notifications.NotifyAsync(user, NotificationTypes.BonusExchanged,
            new Dictionary<string, object?> { ["points"] = offer.CostPoints.ToString("0.##"), ["offer"] = offer.Name }, ct);
        await db.SaveChangesAsync(ct);
        return package;
    }

    public Task<List<BonusEntry>> LinkedToTransactionAsync(int transactionId, CancellationToken ct = default) =>
        db.BonusEntries.Where(e => e.SourceTransactionId == transactionId).ToListAsync(ct);

    /// <summary>Скасовує пов'язані нарахування (частина каскадного рефанду). Не зберігає.</summary>
    public decimal CancelLinked(IEnumerable<BonusEntry> linked, int transactionId, string reason)
    {
        decimal total = 0;
        var now = clock.Now();
        foreach (var e in linked.Where(e => e.Status == BonusStatus.Active))
        {
            total += e.Remaining;
            db.BonusMovements.Add(new BonusMovement
            {
                UserId = e.UserId, BonusEntryId = e.Id, Delta = -e.Remaining, Reason = BonusMovementReason.Cancel,
                RelatedTransactionId = transactionId, Description = reason, CreatedAt = now,
            });
            e.Remaining = 0;
            e.Status = BonusStatus.Cancelled;
        }
        return total;
    }
}
