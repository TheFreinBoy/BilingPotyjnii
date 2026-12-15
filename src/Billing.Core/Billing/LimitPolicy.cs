namespace Billing.Core.Billing;

public enum LimitStatus { Normal = 0, Warning = 1, Exceeded = 2 }

/// <summary>Визначення статусу місячного ліміту трафіку (US19, BILL-32).</summary>
public static class LimitPolicy
{
    public static LimitStatus GetStatus(decimal usedMb, decimal limitMb)
    {
        if (usedMb > limitMb)
            return LimitStatus.Exceeded;
        if (usedMb >= limitMb * 0.8m)
            return LimitStatus.Warning;
        return LimitStatus.Normal;
    }
}
