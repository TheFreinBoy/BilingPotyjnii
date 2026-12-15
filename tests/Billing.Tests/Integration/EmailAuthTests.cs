using Billing.Core.Accounts;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>Реєстрація та вхід через e-mail (номер телефону при реєстрації обов'язковий).</summary>
public sealed class EmailAuthTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task RegisterWithEmail_ValidEmailAndSmsCodes_UserHasEmailAndPhone()
    {
        // Arrange
        await _t.Auth.RequestEmailRegistrationCodeAsync(" New.User@Example.TEST ", "0671234321");

        // Act
        var user = await _t.Auth.RegisterWithEmailAsync("new.user@example.test", "0671234321", "123456", "123456", "Secret123", "Пошта Тест");

        // Assert
        Assert.Equal("new.user@example.test", user.Email);
        Assert.Equal("+380671234321", user.Phone);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m =>
            m.Channel == NotificationChannel.Email && m.Recipient == "new.user@example.test" && m.Body.Contains("123456")), It.IsAny<CancellationToken>()), Times.Once);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m =>
            m.Channel == NotificationChannel.Sms && m.Recipient == "+380671234321" && m.Body.Contains("123456")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("123456", "")]
    [InlineData("123456", "654321")]
    [InlineData("654321", "123456")]
    public async Task RegisterWithEmail_MissingOrWrongCode_InvalidCodeAndNoUser(string emailCode, string smsCode)
    {
        // Arrange
        await _t.Auth.RequestEmailRegistrationCodeAsync("two@example.test", "0671234321");

        // Act
        var ex = await Assert.ThrowsAsync<BillingException>(() =>
            _t.Auth.RegisterWithEmailAsync("two@example.test", "0671234321", emailCode, smsCode, "Secret123", "Пошта Тест"));

        // Assert
        Assert.Equal(ErrorCodes.InvalidCode, ex.Code);
        await using var fresh = _t.NewContext();
        Assert.False(await fresh.Users.AnyAsync());
    }

    [Fact]
    public async Task RegisterWithEmail_WrongSmsCode_EmailCodeStaysUsable()
    {
        // Arrange — помилка в SMS-коді не повинна «спалювати» код з листа.
        await _t.Auth.RequestEmailRegistrationCodeAsync("three@example.test", "0671234321");
        await Assert.ThrowsAsync<BillingException>(() =>
            _t.Auth.RegisterWithEmailAsync("three@example.test", "0671234321", "123456", "000000", "Secret123", "Пошта Тест"));

        // Act
        var user = await _t.Auth.RegisterWithEmailAsync("three@example.test", "0671234321", "123456", "123456", "Secret123", "Пошта Тест");

        // Assert
        Assert.Equal("three@example.test", user.Email);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    public async Task RequestEmailRegistrationCode_WithoutValidPhone_Rejected(string phone)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() => _t.Auth.RequestEmailRegistrationCodeAsync("a@example.test", phone));

        Assert.Equal(ErrorCodes.InvalidPhone, ex.Code);
        Assert.False(await _t.NewContext().OtpCodes.AnyAsync());
    }

    [Fact]
    public async Task RequestEmailRegistrationCode_EmailTaken_Rejected()
    {
        var existing = await _t.AddUserAsync();
        existing.Email = "taken@example.test";
        await _t.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.RequestEmailRegistrationCodeAsync("TAKEN@example.test", "0501112233"));

        Assert.Equal(ErrorCodes.EmailTaken, ex.Code);
    }

    [Fact]
    public async Task RequestEmailRegistrationCode_PhoneTaken_Rejected()
    {
        await _t.AddUserAsync("+380671112233");

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.RequestEmailRegistrationCodeAsync("free@example.test", "+380671112233"));

        Assert.Equal(ErrorCodes.PhoneTaken, ex.Code);
    }

    [Fact]
    public async Task LoginWithPassword_ByEmailCaseInsensitive_Succeeds()
    {
        var user = await _t.AddUserAsync();
        user.Email = "olena@example.test";
        await _t.Db.SaveChangesAsync();

        var logged = await _t.Auth.LoginWithPasswordAsync("Olena@Example.test", "Test12345");

        Assert.Equal(user.Id, logged.Id);
    }

    [Fact]
    public async Task LoginWithCode_ByEmail_CodeSentByEmailAndAccepted()
    {
        var user = await _t.AddUserAsync();
        user.Email = "olena@example.test";
        await _t.Db.SaveChangesAsync();

        var target = await _t.Auth.RequestLoginCodeAsync("olena@example.test");
        var logged = await _t.Auth.LoginWithCodeAsync("olena@example.test", "123456");

        Assert.Equal("olena@example.test", target);
        Assert.Equal(user.Id, logged.Id);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Email), It.IsAny<CancellationToken>()), Times.Once);
    }
}
