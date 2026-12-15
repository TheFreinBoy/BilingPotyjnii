using System.Globalization;
using Billing.Core.Common;

namespace Billing.Tests.Unit;

/// <summary>US3/US14 · BILL-6, BILL-27: класи еквівалентності та граничні значення суми поповнення.</summary>
public class MoneyTests
{
    [Theory]
    [InlineData("0.01")]
    [InlineData("100")]
    [InlineData("100000")]
    public void ValidateAmount_ValidClass_Accepted(string amount)
    {
        var value = decimal.Parse(amount, CultureInfo.InvariantCulture);

        Assert.Equal(value, Money.ValidateAmount(value));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.01")]
    [InlineData("100000.01")]
    [InlineData("10.999")]
    public void ValidateAmount_InvalidClass_Throws(string amount)
    {
        var ex = Assert.Throws<ValidationException>(() => Money.ValidateAmount(decimal.Parse(amount, CultureInfo.InvariantCulture)));

        Assert.Equal(ErrorCodes.InvalidAmount, ex.Code);
    }

    [Theory]
    [InlineData("1,5", "1.5")]
    [InlineData(" 1 000.25 ", "1000.25")]
    public void Parse_CommaOrSpaces_IndependentOfCulture(string text, string expected)
    {
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Money.Parse(text));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("NaN")]
    public void Parse_NotANumber_Throws(string? text)
    {
        Assert.Throws<ValidationException>(() => Money.Parse(text));
    }

    [Theory]
    [InlineData("2.345", "2.35")]
    [InlineData("2.344", "2.34")]
    public void Round_MidpointAwayFromZero(string value, string expected)
    {
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture),
            Money.Round(decimal.Parse(value, CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Format_UsesSpaceGroupingAndCurrency()
    {
        Assert.Equal("1 234.50 грн", Money.Format(1234.5m));
    }
}
