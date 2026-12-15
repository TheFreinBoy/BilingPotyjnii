using Billing.Core.Billing;

namespace Billing.Tests.Unit;

/// <summary>
/// Тести, дописані після ручної мутаційної перевірки (docs/mutation-testing.md): кожен убиває мутанта,
/// що вижив у першому прогоні (M06, M11, M12).
/// </summary>
public class MutationGapTests
{
    private static readonly DateTime Now = new(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact] // M06
    public void Split_NegativeBonusBalance_TreatedAsZero()
    {
        var result = SplitBilling.Split(50m, bonusAvailable: -10m, mainAvailable: 100m);

        Assert.True(result.Success);
        Assert.Equal(0m, result.FromBonus);
        Assert.Equal(50m, result.FromMain);
    }

    [Fact] // M11
    public void Rate_PackageExpiringExactlyNow_NotUsed()
    {
        var expiring = new PackageSlice(1, 1000, Now, IsBonus: false);

        var r = TrafficRating.Rate(10, [expiring], 0m, 0m, now: Now);

        Assert.False(r.Allowed);
        Assert.Equal("PACKAGES_EXHAUSTED", r.DenyReason);
    }

    [Fact] // M12
    public void Rate_MoneyExactlyEnoughForOverflow_Allowed()
    {
        var r = TrafficRating.Rate(150, [new PackageSlice(1, 100, Now.AddDays(5), false)], 0.05m, mainAvailable: 2.50m, now: Now);

        Assert.True(r.Allowed);
        Assert.Equal(2.50m, r.MoneyCharged);
    }
}
