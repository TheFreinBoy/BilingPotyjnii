using Billing.Core.Common;
using Billing.Core.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Billing;

/// <summary>Витрати абонента за один календарний місяць (UTC, NFR-C-4), розкладені за видами.</summary>
public sealed record MonthlySpending(int Year, int Month, decimal Subscription, decimal Addons, decimal Usage, decimal TopUps)
{
    public decimal Total => Subscription + Addons + Usage;
    public string Key => $"{Year:D4}-{Month:D2}";
}

/// <summary>
/// Динаміка витрат для графіка в кабінеті: абонплата, додаткові пакети, споживання поза пакетом
/// та поповнення — з реальних фінансових транзакцій.
/// </summary>
public class SpendingService(IBillingDb db, TimeProvider clock)
{
    public const int MaxMonths = 24;

    public async Task<IReadOnlyList<MonthlySpending>> MonthlyAsync(int userId, int months = 12, CancellationToken ct = default)
    {
        months = Math.Clamp(months, 1, MaxMonths);
        var current = ClockExtensions.MonthStart(clock.Now());
        var from = current.AddMonths(-(months - 1));

        var rows = await db.Transactions.AsNoTracking()
            .Where(t => t.UserId == userId && t.CreatedAt >= from && t.Status == TransactionStatus.Completed
                        && (t.Type == TransactionType.Charge || t.Type == TransactionType.ExternalPayment || t.Type == TransactionType.TopUp))
            .Select(t => new { t.Type, t.Amount, t.TariffId, t.Description, t.CreatedAt })
            .ToListAsync(ct);

        var result = new List<MonthlySpending>(months);
        for (var i = 0; i < months; i++)
        {
            var start = from.AddMonths(i);
            var end = start.AddMonths(1);
            decimal sub = 0, addons = 0, usage = 0, topups = 0;
            foreach (var t in rows.Where(r => r.CreatedAt >= start && r.CreatedAt < end))
            {
                switch (Classify(t.Type, t.TariffId, t.Description))
                {
                    case SpendKind.Subscription: sub += t.Amount; break;
                    case SpendKind.Addon: addons += t.Amount; break;
                    case SpendKind.Usage: usage += t.Amount; break;
                    case SpendKind.TopUp: topups += t.Amount; break;
                }
            }
            result.Add(new MonthlySpending(start.Year, start.Month, sub, addons, usage, topups));
        }
        return result;
    }

    public enum SpendKind { Subscription, Addon, Usage, TopUp }

    /// <summary>
    /// Правило класифікації: списання «поза пакетом» — споживання; списання з прив'язкою до тарифу
    /// або пряма оплата інвойсу — абонплата; інші списання — додаткові пакети.
    /// </summary>
    public static SpendKind Classify(TransactionType type, int? tariffId, string description) => type switch
    {
        TransactionType.TopUp => SpendKind.TopUp,
        TransactionType.ExternalPayment => SpendKind.Subscription,
        _ when description.Contains("поза пакетом", StringComparison.OrdinalIgnoreCase) => SpendKind.Usage,
        _ when tariffId is not null => SpendKind.Subscription,
        _ => SpendKind.Addon,
    };
}
