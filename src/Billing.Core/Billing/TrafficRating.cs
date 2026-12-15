namespace Billing.Core.Billing;

/// <summary>Знімок пакета, переданий у чистий алгоритм тарифікації.</summary>
public sealed record PackageSlice(int Id, int Remaining, DateTime ExpiresAt, bool IsBonus);

public sealed record PackageDeduction(int PackageId, int Amount);

public sealed record RatingResult(
    bool Allowed,
    IReadOnlyList<PackageDeduction> Deductions,
    int UnitsFromMoney,
    decimal MoneyCharged,
    string? DenyReason)
{
    public int UnitsFromPackages => Deductions.Sum(d => d.Amount);
}

/// <summary>
/// Тарифікація споживання з пріоритетом пакетів (рис. 3.3.2, FR 2.6.4, 2.6.5).
/// Пакети кожної групи (бонусні / оплачені) перебираються за зростанням дати завершення —
/// першим витрачається пакет, що згорить найраніше. Залишок, не покритий пакетами,
/// оплачується з основного балансу за ціною тарифу або запит відхиляється.
/// Операція «все або нічого»: при відмові нічого не списується.
/// </summary>
public static class TrafficRating
{
    public static RatingResult Rate(
        int requested,
        IEnumerable<PackageSlice> packages,
        decimal unitPrice,
        decimal mainAvailable,
        IReadOnlyList<ChargingSource>? order = null,
        DateTime? now = null)
    {
        if (requested <= 0)
            throw new Common.ValidationException(Common.ErrorCodes.InvalidAmount, "Обсяг запиту має бути додатним.");
        order ??= SplitBilling.DefaultOrder;
        var moment = now ?? DateTime.MinValue;
        var usable = packages.Where(p => p.Remaining > 0 && p.ExpiresAt > moment).ToList();

        var remainder = requested;
        var deductions = new List<PackageDeduction>();
        var unitsFromMoney = 0;
        decimal money = 0;

        foreach (var source in order)
        {
            if (remainder == 0) break;
            switch (source)
            {
                case ChargingSource.Bonus:
                case ChargingSource.Package:
                    var isBonus = source == ChargingSource.Bonus;
                    foreach (var p in usable.Where(p => p.IsBonus == isBonus)
                                 .OrderBy(p => p.ExpiresAt).ThenBy(p => p.Id))
                    {
                        if (remainder == 0) break;
                        var take = Math.Min(p.Remaining, remainder);
                        deductions.Add(new PackageDeduction(p.Id, take));
                        remainder -= take;
                    }
                    break;
                case ChargingSource.MainBalance:
                    if (unitPrice <= 0) break;
                    var cost = Common.Money.Round(remainder * unitPrice);
                    if (cost > mainAvailable)
                        return Deny("INSUFFICIENT_FUNDS");
                    money = cost;
                    unitsFromMoney = remainder;
                    remainder = 0;
                    break;
            }
        }

        if (remainder > 0)
            return Deny(unitPrice <= 0 ? "PACKAGES_EXHAUSTED" : "INSUFFICIENT_FUNDS");
        return new RatingResult(true, deductions, unitsFromMoney, money, null);
    }

    private static RatingResult Deny(string reason) => new(false, [], 0, 0, reason);
}
