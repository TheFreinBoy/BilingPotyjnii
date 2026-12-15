using Billing.Core.Common;

namespace Billing.Core.Bonuses;

public sealed record BonusAllocation(int EntryId, decimal Amount);

/// <summary>Чисті правила програми лояльності.</summary>
public static class BonusPolicy
{
    /// <summary>Нарахування за поповнення: найвигідніша активна акція, поріг якої досягнуто (FR 2.6.2).</summary>
    public static (BonusPromotion? Promotion, decimal Points) CalculateAccrual(decimal topUp, IEnumerable<BonusPromotion> promotions)
    {
        var best = promotions
            .Where(p => p.IsActive && p.Percent > 0 && topUp >= p.MinTopUp)
            .Select(p => (Promotion: p, Points: Money.Round(topUp * p.Percent / 100m)))
            .OrderByDescending(x => x.Points)
            .FirstOrDefault();
        return best.Promotion is null || best.Points <= 0 ? (null, 0m) : (best.Promotion, best.Points);
    }

    /// <summary>Доступний бонусний баланс: прострочені та скасовані бонуси не враховуються.</summary>
    public static decimal Available(IEnumerable<BonusEntry> entries, DateTime now) =>
        entries.Where(e => e.IsAvailable(now)).Sum(e => e.Remaining);

    /// <summary>Розподіл списання між нарахуваннями: першими витрачаються бонуси з найближчим строком дії.</summary>
    public static IReadOnlyList<BonusAllocation> Allocate(IEnumerable<BonusEntry> entries, decimal amount, DateTime now)
    {
        if (amount < 0) throw new ValidationException(ErrorCodes.InvalidAmount, "Сума списання не може бути від'ємною.");
        var result = new List<BonusAllocation>();
        var remainder = amount;
        foreach (var e in entries.Where(e => e.IsAvailable(now)).OrderBy(e => e.ExpiresAt).ThenBy(e => e.Id))
        {
            if (remainder == 0) break;
            var take = Math.Min(e.Remaining, remainder);
            result.Add(new BonusAllocation(e.Id, take));
            remainder -= take;
        }
        if (remainder > 0)
            throw new BillingException(ErrorCodes.InsufficientBonuses, "Недостатньо бонусів.");
        return result;
    }

    /// <summary>
    /// Чи можна скасувати бонуси, нараховані за транзакцію (каскадне скасування, FR 1.4.2–1.4.4).
    /// Неможливо, якщо будь-яке з нарахувань уже частково або повністю витрачено.
    /// </summary>
    public static bool CanCancel(IEnumerable<BonusEntry> linked) =>
        linked.All(e => e.Status == BonusStatus.Cancelled || e.Remaining == e.Amount);
}
