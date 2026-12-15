using Billing.Core.Billing;
using Billing.Core.Common;

namespace Billing.Tests.Unit;

/// <summary>US18 · BILL-31: тарифікація трафіку з пріоритетом пакетів (рис. 3.3.2, FR 2.6.4–2.6.5).</summary>
public class TrafficRatingTests
{
    private static readonly DateTime Now = new(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

    private static PackageSlice Pkg(int id, int remaining, int daysLeft, bool bonus = false) =>
        new(id, remaining, Now.AddDays(daysLeft), bonus);

    [Fact]
    public void Rate_BonusAndPaidPackages_BonusPackageUsedFirst()
    {
        var packages = new[] { Pkg(1, 1000, 1), Pkg(2, 500, 20, bonus: true) };

        var r = TrafficRating.Rate(300, packages, 0.05m, 0, now: Now);

        Assert.True(r.Allowed);
        Assert.Equal([new PackageDeduction(2, 300)], r.Deductions);
    }

    [Fact]
    public void Rate_TwoPaidPackages_EarliestExpiryFirst()
    {
        var packages = new[] { Pkg(1, 1000, 25), Pkg(2, 100, 3), Pkg(3, 1000, 10) };

        var r = TrafficRating.Rate(150, packages, 0, 0, now: Now);

        Assert.Equal([new PackageDeduction(2, 100), new PackageDeduction(3, 50)], r.Deductions);
    }

    [Fact]
    public void Rate_PackagesExhausted_OverflowChargedAtUnitPrice()
    {
        var r = TrafficRating.Rate(150, [Pkg(1, 100, 5)], 0.05m, mainAvailable: 10m, now: Now);

        Assert.True(r.Allowed);
        Assert.Equal(100, r.UnitsFromPackages);
        Assert.Equal(50, r.UnitsFromMoney);
        Assert.Equal(2.50m, r.MoneyCharged);
    }

    [Fact]
    public void Rate_NoOverflowPrice_DeniedPackagesExhausted()
    {
        var r = TrafficRating.Rate(150, [Pkg(1, 100, 5)], 0m, 1000m, now: Now);

        Assert.False(r.Allowed);
        Assert.Equal("PACKAGES_EXHAUSTED", r.DenyReason);
    }

    [Fact]
    public void Rate_NotEnoughMoney_DeniedAndNothingDeducted()
    {
        var r = TrafficRating.Rate(150, [Pkg(1, 100, 5)], 0.05m, mainAvailable: 2.49m, now: Now);

        Assert.False(r.Allowed);
        Assert.Equal("INSUFFICIENT_FUNDS", r.DenyReason);
        Assert.Empty(r.Deductions);
        Assert.Equal(0m, r.MoneyCharged);
    }

    [Fact]
    public void Rate_ExpiredPackage_Ignored()
    {
        var r = TrafficRating.Rate(10, [Pkg(1, 100, -1), Pkg(2, 100, 2)], 0, 0, now: Now);

        Assert.Equal(2, Assert.Single(r.Deductions).PackageId);
    }

    [Fact]
    public void Rate_RulesPackageBeforeBonus_PaidPackageUsedFirst()
    {
        var order = new[] { ChargingSource.Package, ChargingSource.Bonus, ChargingSource.MainBalance };

        var r = TrafficRating.Rate(100, [Pkg(1, 500, 20), Pkg(2, 500, 1, bonus: true)], 0, 0, order, Now);

        Assert.Equal(1, Assert.Single(r.Deductions).PackageId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rate_NonPositiveRequest_Throws(int amount)
    {
        Assert.Throws<ValidationException>(() => TrafficRating.Rate(amount, [], 0, 0, now: Now));
    }
}
