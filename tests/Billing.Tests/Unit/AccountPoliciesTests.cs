using Billing.Core.Accounts;
using Billing.Core.Common;

namespace Billing.Tests.Unit;

/// <summary>US10 · BILL-23 / US11 · BILL-24: валідація номера, пароля, e-mail, категорії.</summary>
public class AccountPoliciesTests
{
    [Theory]
    [InlineData("+380671112233", "+380671112233")]
    [InlineData("380671112233", "+380671112233")]
    [InlineData("0671112233", "+380671112233")]
    [InlineData("+38 (067) 111-22-33", "+380671112233")]
    public void Normalize_ValidForms_ReturnsE164(string input, string expected)
    {
        Assert.Equal(expected, PhoneNumber.Normalize(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("+48671112233")]
    [InlineData("+3806711122334")]
    [InlineData("abc")]
    public void Normalize_InvalidInput_ThrowsInvalidPhone(string input)
    {
        var ex = Assert.Throws<ValidationException>(() => PhoneNumber.Normalize(input));

        Assert.Equal(ErrorCodes.InvalidPhone, ex.Code);
    }

    [Fact]
    public void Mask_E164_HidesMiddleDigits()
    {
        Assert.Equal("+380 67 *** ** 33", PhoneNumber.Mask("+380671112233"));
    }

    [Theory]
    [InlineData("Abcdefg1")]
    [InlineData("пароль123")]
    public void PasswordValidate_StrongEnough_DoesNotThrow(string password)
    {
        var ex = Record.Exception(() => PasswordPolicy.Validate(password));

        Assert.Null(ex);
    }

    [Theory]
    [InlineData("Abcdef1")]
    [InlineData("abcdefgh")]
    [InlineData("12345678")]
    [InlineData(null)]
    public void PasswordValidate_Weak_ThrowsWeakPassword(string? password)
    {
        var ex = Assert.Throws<ValidationException>(() => PasswordPolicy.Validate(password));

        Assert.Equal(ErrorCodes.WeakPassword, ex.Code);
    }

    [Fact]
    public void PasswordHasher_HashAndVerify_OnlyOriginalPasswordMatches()
    {
        var hash = PasswordHasher.Hash("Secret123");

        Assert.True(PasswordHasher.Verify("Secret123", hash));
        Assert.False(PasswordHasher.Verify("secret123", hash));
        Assert.DoesNotContain("Secret123", hash);
    }

    [Fact]
    public void PasswordHasher_Hash_IsBcrypt()
    {
        var hash = PasswordHasher.Hash("Secret123");

        Assert.StartsWith("$2", hash);
        Assert.False(PasswordHasher.NeedsRehash(hash));
    }

    [Fact]
    public void PasswordHasher_LegacyPbkdf2_StillVerifiesAndNeedsRehash()
    {
        var legacy = PasswordHasher.HashLegacyPbkdf2("Secret123", iterations: 1_000);

        Assert.True(PasswordHasher.Verify("Secret123", legacy));
        Assert.False(PasswordHasher.Verify("Secret124", legacy));
        Assert.True(PasswordHasher.NeedsRehash(legacy));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("pbkdf2$x$y$z")]
    [InlineData("$2a$10$tooshort")]
    public void PasswordHasher_MalformedHash_NotVerified(string stored)
    {
        Assert.False(PasswordHasher.Verify("Secret123", stored));
    }

    [Fact]
    public void PhoneNumber_DeletedRange_RejectedAndPlaceholderUnique()
    {
        Assert.False(PhoneNumber.TryNormalize("+380001234567", out _));
        Assert.Equal("+380000000042", PhoneNumber.DeletedPlaceholder(42));
        Assert.Equal(13, PhoneNumber.DeletedPlaceholder(9_999_999).Length);
        Assert.NotEqual(PhoneNumber.DeletedPlaceholder(1), PhoneNumber.DeletedPlaceholder(10));
    }

    [Fact]
    public void PasswordHasher_SamePassword_DifferentSalt()
    {
        Assert.NotEqual(PasswordHasher.Hash("Secret123"), PasswordHasher.Hash("Secret123"));
    }

    [Theory]
    [InlineData("User@Example.com", "user@example.com")]
    [InlineData("  ", null)]
    public void EmailNormalize_Valid_Lowercased(string input, string? expected)
    {
        Assert.Equal(expected, EmailAddress.Normalize(input));
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("a@b")]
    public void EmailNormalize_Invalid_Throws(string input)
    {
        Assert.Throws<ValidationException>(() => EmailAddress.Normalize(input));
    }

    [Theory]
    [InlineData(2001, 10, 15, SubscriberCategory.Youth)]    // рівно 25 років
    [InlineData(2000, 10, 15, SubscriberCategory.Standard)] // 26
    [InlineData(1966, 10, 16, SubscriberCategory.Standard)] // 59, день народження завтра
    [InlineData(1966, 10, 15, SubscriberCategory.Senior)]   // рівно 60
    public void CategoryDetermine_AgeBoundaries(int y, int m, int d, SubscriberCategory expected)
    {
        var today = new DateOnly(2026, 10, 15);

        Assert.Equal(expected, CategoryPolicy.Determine(new DateOnly(y, m, d), today, 25, 60));
    }

    [Fact]
    public void CategoryDetermine_NoBirthDate_Standard()
    {
        Assert.Equal(SubscriberCategory.Standard, CategoryPolicy.Determine(null, new DateOnly(2026, 1, 1), 25, 60));
    }

    [Theory]
    [InlineData(60, 60)]
    [InlineData(61, 60)]
    [InlineData(10, 60)]
    public void ValidateThresholds_OverlappingRanges_Throws(int youth, int senior)
    {
        Assert.Throws<ValidationException>(() => CategoryPolicy.ValidateThresholds(youth, senior));
    }
}
