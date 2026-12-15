using Billing.Core.Common;

namespace Billing.Core.Billing;

public enum LimitStatus { Normal = 0, Warning = 1, Exceeded = 2 }

/// <summary>
/// Визначення статусу місячного ліміту трафіку (US19, BILL-32):
/// normal (&lt; 80 %), warning (від 80 % до 100 % включно), exceeded (&gt; 100 %).
/// </summary>
public static class LimitPolicy
{
    /// <summary>Частка ліміту, з якої абонент отримує попередження.</summary>
    public const decimal WarningThreshold = 0.8m;

    public static LimitStatus GetStatus(decimal usedMb, decimal limitMb)
    {
        if (limitMb <= 0)
            throw new ValidationException(ErrorCodes.InvalidLimit, "Ліміт має бути більшим за нуль.");
        if (usedMb < 0)
            throw new ValidationException(ErrorCodes.InvalidLimit, "Спожитий обсяг не може бути від'ємним.");

        if (usedMb > limitMb)
            return LimitStatus.Exceeded;
        return usedMb >= limitMb * WarningThreshold ? LimitStatus.Warning : LimitStatus.Normal;
    }

    /// <summary>Відсоток використання ліміту, округлений до цілого (для індикатора в кабінеті).</summary>
    public static int UsagePercent(decimal usedMb, decimal limitMb) =>
        limitMb <= 0 ? 0 : (int)Math.Min(999, Math.Round(usedMb * 100m / limitMb, MidpointRounding.AwayFromZero));

    /// <summary>Чи блокувати запит на <paramref name="requestMb"/> МБ з огляду на ліміт.</summary>
    public static bool WouldExceed(decimal usedMb, decimal requestMb, decimal limitMb) =>
        GetStatus(usedMb + requestMb, limitMb) == LimitStatus.Exceeded;
}
