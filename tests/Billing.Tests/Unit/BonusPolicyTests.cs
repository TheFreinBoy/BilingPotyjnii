using System.Globalization;
using Billing.Core.Bonuses;
using Billing.Core.Common;

namespace Billing.Tests.Unit;

/// <summary>US15/US16/US8 · BILL-28, BILL-29, BILL-11: правила програми лояльності.</summary>
public class BonusPolicyTests
{
    private static readonly DateTime Now = new(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly List<BonusPromotion> _promotions =
    [
        new() { Id = 1, Name = "5%", MinTopUp = 100, Percent = 5, IsActive = true },
        new() { Id = 2, Name = "10%", MinTopUp = 500, Percent = 10, IsActive = true },
        new() { Id = 3, Name = "50% вимкнена", MinTopUp = 0, Percent = 50, IsActive = false },
    ];

    private static BonusEntry Entry(int id, decimal remaining, int daysLeft, BonusStatus status = BonusStatus.Active, decimal? amount = null) =>
        new() { Id = id, Amount = amount ?? remaining, Remaining = remaining, ExpiresAt = Now.AddDays(daysLeft), Status = status };

    [Theory]
    [InlineData("99.99", "0")]
    [InlineData("100", "5")]
    [InlineData("499.99", "25")]
    [InlineData("500", "50")]
    public void CalculateAccrual_ThresholdBoundaries_BestActivePromotion(string topUp, string expected)
    {
        var (_, points) = BonusPolicy.CalculateAccrual(decimal.Parse(topUp, CultureInfo.InvariantCulture), _promotions);

        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), points);
    }

    [Fact]
    public void Available_ExpiredAndCancelled_NotCounted()
    {
        var entries = new[] { Entry(1, 10, 5), Entry(2, 30, -1), Entry(3, 7, 5, BonusStatus.Cancelled) };

        Assert.Equal(10m, BonusPolicy.Available(entries, Now));
    }

    [Fact]
    public void Allocate_SeveralEntries_NearestExpiryFirst()
    {
        var entries = new[] { Entry(1, 50, 30), Entry(2, 20, 2), Entry(3, 40, 10) };

        var allocations = BonusPolicy.Allocate(entries, 50, Now);

        Assert.Equal([new BonusAllocation(2, 20), new BonusAllocation(3, 30)], allocations);
    }

    [Fact]
    public void Allocate_NotEnoughPoints_Throws()
    {
        var ex = Assert.Throws<BillingException>(() => BonusPolicy.Allocate([Entry(1, 10, 5)], 10.01m, Now));

        Assert.Equal(ErrorCodes.InsufficientBonuses, ex.Code);
    }

    [Fact]
    public void CanCancel_UntouchedEntries_True()
    {
        Assert.True(BonusPolicy.CanCancel([Entry(1, 5, 10), Entry(2, 0, 10, BonusStatus.Cancelled, 5)]));
    }

    [Fact]
    public void CanCancel_PartiallySpentEntry_False()
    {
        Assert.False(BonusPolicy.CanCancel([Entry(1, 10, 10, amount: 50)]));
    }
}
