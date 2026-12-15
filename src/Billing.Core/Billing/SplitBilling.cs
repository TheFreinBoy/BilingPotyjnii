using Billing.Core.Common;

namespace Billing.Core.Billing;

/// <summary>Результат розподілу вартості між бонусами та основним балансом.</summary>
public sealed record SplitResult(bool Success, decimal FromBonus, decimal FromMain, decimal Shortage)
{
    public decimal Total => FromBonus + FromMain;
}

/// <summary>
/// Алгоритм Split Billing (рис. 3.3.1 специфікації): Remainder = Cost; послідовно
/// використовуємо джерела в порядку правил тарифікації. Якщо разом коштів недостатньо —
/// нічого не списується (резерв бонусів скасовується).
/// </summary>
public static class SplitBilling
{
    public static readonly IReadOnlyList<ChargingSource> DefaultOrder =
        [ChargingSource.Bonus, ChargingSource.Package, ChargingSource.MainBalance];

    public static SplitResult Split(decimal cost, decimal bonusAvailable, decimal mainAvailable,
        IReadOnlyList<ChargingSource>? order = null)
    {
        if (cost < 0) throw new ValidationException(ErrorCodes.InvalidAmount, "Вартість не може бути від'ємною.");
        order ??= DefaultOrder;
        var remainder = cost;
        decimal fromBonus = 0, fromMain = 0;
        foreach (var source in order)
        {
            if (remainder == 0) break;
            switch (source)
            {
                case ChargingSource.Bonus:
                    fromBonus = Math.Min(Math.Max(bonusAvailable, 0), remainder);
                    remainder -= fromBonus;
                    break;
                case ChargingSource.MainBalance:
                    fromMain = Math.Min(Math.Max(mainAvailable, 0), remainder);
                    remainder -= fromMain;
                    break;
            }
        }
        return remainder == 0
            ? new SplitResult(true, fromBonus, fromMain, 0)
            : new SplitResult(false, 0, 0, remainder);
    }
}
