using Billing.Core.Common;

namespace Billing.Core.Billing;

public enum LimitStatus { Normal = 0, Warning = 1, Exceeded = 2 }

/// <summary>Визначення статусу місячного ліміту трафіку (US19, BILL-32).</summary>
public static class LimitPolicy
{
    public static LimitStatus GetStatus(decimal usedMb, decimal limitMb)
    {
        if (limitMb <= 0)
            throw new ValidationException(ErrorCodes.InvalidLimit, "Ліміт має бути більшим за нуль.");
        if (usedMb < 0)
            throw new ValidationException(ErrorCodes.InvalidLimit, "Спожитий обсяг не може бути від'ємним.");
        if (usedMb > limitMb)
            return LimitStatus.Exceeded;
        if (usedMb >= limitMb * 0.8m)
            return LimitStatus.Warning;
        return LimitStatus.Normal;
    }
}
