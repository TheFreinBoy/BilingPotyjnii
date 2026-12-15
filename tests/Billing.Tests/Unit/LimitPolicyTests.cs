using System.Globalization;
using Billing.Core.Billing;

namespace Billing.Tests.Unit;

public class LimitPolicyTests
{
    private static decimal D(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("0", "1000", LimitStatus.Normal)]
    [InlineData("799.99", "1000", LimitStatus.Normal)]
    [InlineData("800", "1000", LimitStatus.Warning)]
    [InlineData("1000", "1000", LimitStatus.Warning)]
    [InlineData("1000.01", "1000", LimitStatus.Exceeded)]
    public void GetStatus_ReturnsStatusByBoundaries(string used, string limit, LimitStatus expected)
    {
        var status = LimitPolicy.GetStatus(D(used), D(limit));

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void GetStatus_RejectsNonPositiveLimit(string limit)
    {
        var ex = Assert.Throws<Billing.Core.Common.ValidationException>(() => LimitPolicy.GetStatus(10m, D(limit)));

        Assert.Equal(Billing.Core.Common.ErrorCodes.InvalidLimit, ex.Code);
    }

    [Fact]
    public void GetStatus_RejectsNegativeUsage()
    {
        Assert.Throws<Billing.Core.Common.ValidationException>(() => LimitPolicy.GetStatus(-0.01m, 1000m));
    }
}
