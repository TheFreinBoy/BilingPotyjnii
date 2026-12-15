using Billing.Core.Common;
using Billing.Core.Tariffs;

namespace Billing.Core.Recommendations;

/// <summary>Профіль споживання абонента на місяць.</summary>
public sealed record UsageProfile(int DataMb, int Minutes, int Sms, int RoamingMb)
{
    public static UsageProfile Empty => new(0, 0, 0, 0);
}

public sealed record CostBreakdown(decimal Subscription, decimal ExtraData, decimal ExtraVoice, decimal ExtraSms, decimal Roaming, bool DataBlocked)
{
    public decimal Total => Subscription + ExtraData + ExtraVoice + ExtraSms + Roaming;
}

/// <summary>
/// Єдині правила розрахунку ціни для рекомендацій, симулятора та сповіщень (FR 2.3.4).
/// </summary>
public static class PriceCalculator
{
    public static CostBreakdown MonthlyCost(Tariff t, UsageProfile u)
    {
        var extraMb = Math.Max(0, u.DataMb - t.DataMbIncluded);
        var extraMin = Math.Max(0, u.Minutes - t.MinutesIncluded);
        var extraSms = Math.Max(0, u.Sms - t.SmsIncluded);
        var dataBlocked = extraMb > 0 && t.ExtraMbPrice <= 0;
        return new CostBreakdown(
            t.MonthlyPrice,
            Money.Round(extraMb * t.ExtraMbPrice),
            Money.Round(extraMin * t.ExtraMinutePrice),
            Money.Round(extraSms * t.ExtraSmsPrice),
            Money.Round(u.RoamingMb * t.RoamingMbPrice),
            dataBlocked);
    }
}
