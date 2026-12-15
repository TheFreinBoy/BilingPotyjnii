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
}
