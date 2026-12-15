using System.Globalization;
using Billing.Core.Billing;
using Billing.Core.Common;

namespace Billing.Tests.Unit;

/// <summary>US17 · BILL-30: Split Billing — бонуси → основний баланс (рис. 3.3.1).</summary>
public class SplitBillingTests
{
    private static decimal D(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    [Fact]
    public void Split_BonusesNotEnough_RemainderFromMainBalance()
    {
        var result = SplitBilling.Split(50m, bonusAvailable: 20m, mainAvailable: 100m);

        Assert.True(result.Success);
        Assert.Equal(20m, result.FromBonus);
        Assert.Equal(30m, result.FromMain);
    }

    [Fact]
    public void Split_BonusesCoverCost_MainBalanceUntouched()
    {
        var result = SplitBilling.Split(50m, 80m, 100m);

        Assert.Equal(50m, result.FromBonus);
        Assert.Equal(0m, result.FromMain);
    }

    [Theory]
    [InlineData("50", "20", "29.99", false)]
    [InlineData("50", "20", "30", true)]
    [InlineData("50", "0", "0", false)]
    [InlineData("0", "0", "0", true)]
    public void Split_BoundaryOfTotalFunds_SuccessOnlyWhenEnough(string cost, string bonus, string main, bool expected)
    {
        var result = SplitBilling.Split(D(cost), D(bonus), D(main));

        Assert.Equal(expected, result.Success);
    }

    [Fact]
    public void Split_InsufficientFunds_NothingChargedAndShortageReported()
    {
        var result = SplitBilling.Split(50m, 20m, 10m);

        Assert.False(result.Success);
        Assert.Equal(0m, result.FromBonus);
        Assert.Equal(0m, result.FromMain);
        Assert.Equal(20m, result.Shortage);
    }

    [Fact]
    public void Split_CustomOrderMainFirst_MainBalanceUsedBeforeBonuses()
    {
        var order = new[] { ChargingSource.MainBalance, ChargingSource.Bonus };

        var result = SplitBilling.Split(50m, 100m, 40m, order);

        Assert.Equal(40m, result.FromMain);
        Assert.Equal(10m, result.FromBonus);
    }

    [Fact]
    public void Split_BonusSourceDisabled_OnlyMainBalanceUsed()
    {
        var result = SplitBilling.Split(50m, 100m, 40m, [ChargingSource.MainBalance]);

        Assert.False(result.Success);
    }

    [Fact]
    public void Split_NegativeCost_Throws()
    {
        Assert.Throws<ValidationException>(() => SplitBilling.Split(-1m, 0, 0));
    }
}
