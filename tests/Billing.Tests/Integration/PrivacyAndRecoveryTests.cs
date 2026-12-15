using System.Text.Json;
using Billing.Core.Accounts;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>
/// bcrypt із переходом зі старого PBKDF2, відновлення пароля через e-mail, підтвердження нового e-mail
/// та права абонента на дані (NFR-S-1, NFR-S-2, NFR-S-3).
/// </summary>
public sealed class PrivacyAndRecoveryTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    private async Task<User> AddUserWithEmailAsync(string phone = "+380671112233", string email = "olena@example.test")
    {
        var user = await _t.AddUserAsync(phone);
        user.Email = email;
        await _t.Db.SaveChangesAsync();
        return user;
    }

    // ---------- bcrypt ----------

    [Fact]
    public async Task Login_LegacyPbkdf2Hash_SucceedsAndRehashesToBcrypt()
    {
        // Arrange
        var user = await _t.AddUserAsync();
        user.PasswordHash = PasswordHasher.HashLegacyPbkdf2("Test12345", iterations: 1_000);
        await _t.Db.SaveChangesAsync();

        // Act
        await _t.Auth.LoginWithPasswordAsync(user.Phone, "Test12345");

        // Assert
        await using var fresh = _t.NewContext();
        var saved = await fresh.Users.SingleAsync();
        Assert.StartsWith("$2", saved.PasswordHash);
        Assert.True(PasswordHasher.Verify("Test12345", saved.PasswordHash));
    }

    [Fact]
    public async Task Login_WrongPasswordOnLegacyHash_HashUnchanged()
    {
        // Arrange
        var user = await _t.AddUserAsync();
        var legacy = PasswordHasher.HashLegacyPbkdf2("Test12345", iterations: 1_000);
        user.PasswordHash = legacy;
        await _t.Db.SaveChangesAsync();

        // Act
        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithPasswordAsync(user.Phone, "Wrong1234"));

        // Assert
        await using var fresh = _t.NewContext();
        Assert.Equal(legacy, (await fresh.Users.SingleAsync()).PasswordHash);
    }

    // ---------- Відновлення пароля через e-mail ----------

    [Fact]
    public async Task ResetPassword_ByEmail_CodeSentByEmailAndPasswordChanged()
    {
        // Arrange
        var user = await AddUserWithEmailAsync();
        var stamp = user.SecurityStamp;

        // Act
        var login = await _t.Auth.RequestPasswordResetAsync(" Olena@Example.TEST ");
        await _t.Auth.ResetPasswordAsync(login, "123456", "NewPass123");

        // Assert
        Assert.Equal("olena@example.test", login);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m =>
            m.Channel == NotificationChannel.Email && m.Recipient == "olena@example.test"), It.IsAny<CancellationToken>()), Times.Once);
        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithPasswordAsync("olena@example.test", "Test12345"));
        var logged = await _t.Auth.LoginWithPasswordAsync("olena@example.test", "NewPass123");
        Assert.NotEqual(stamp, logged.SecurityStamp);
    }

    [Fact]
    public async Task ResetPassword_ByEmail_ValidFor15Minutes()
    {
        // Arrange
        await AddUserWithEmailAsync();
        await _t.Auth.RequestPasswordResetAsync("olena@example.test");
        _t.Clock.Advance(TimeSpan.FromMinutes(16));

        // Act
        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.ResetPasswordAsync("olena@example.test", "123456", "NewPass123"));

        // Assert
        Assert.Equal(ErrorCodes.InvalidCode, ex.Code);
    }

    [Fact]
    public async Task ResetPassword_SmsCodeCannotBeUsedForEmailLogin()
    {
        // Arrange — код з SMS видано для номера, а не для адреси.
        await AddUserWithEmailAsync();
        await _t.Auth.RequestPasswordResetAsync("+380671112233");

        // Act
        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Auth.ResetPasswordAsync("olena@example.test", "123456", "NewPass123"));

        // Assert
        Assert.Equal(ErrorCodes.InvalidCode, ex.Code);
    }

    [Fact]
    public async Task RequestPasswordReset_UnknownEmail_NotFound()
    {
        var ex = await Assert.ThrowsAsync<NotFoundException>(() => _t.Auth.RequestPasswordResetAsync("nobody@example.test"));

        Assert.Equal(ErrorCodes.UserNotFound, ex.Code);
    }

    // ---------- Зміна e-mail з підтвердженням ----------

    [Fact]
    public async Task EmailChange_RequiresCodeFromNewAddress_OldEmailKeptUntilConfirmed()
    {
        // Arrange
        var user = await AddUserWithEmailAsync();

        // Act
        var result = await _t.Profiles.UpdateAsync(user.Id, user.Name, "New@Example.test", "uk");

        // Assert — поки код не введено, діє стара адреса
        Assert.Equal("new@example.test", result.PendingEmail);
        await using (var fresh = _t.NewContext())
            Assert.Equal("olena@example.test", (await fresh.Users.SingleAsync()).Email);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m =>
            m.Channel == NotificationChannel.Email && m.Recipient == "new@example.test"), It.IsAny<CancellationToken>()), Times.Once);

        var wrong = await Assert.ThrowsAsync<BillingException>(() => _t.Profiles.ConfirmEmailChangeAsync(user.Id, "new@example.test", "000000"));
        Assert.Equal(ErrorCodes.InvalidCode, wrong.Code);

        await _t.Profiles.ConfirmEmailChangeAsync(user.Id, "new@example.test", "123456");
        await using (var fresh = _t.NewContext())
            Assert.Equal("new@example.test", (await fresh.Users.SingleAsync()).Email);
    }

    [Fact]
    public async Task EmailChange_CodeIssuedForOtherAddress_Rejected()
    {
        // Arrange
        var user = await AddUserWithEmailAsync();
        await _t.Profiles.RequestEmailChangeAsync(user.Id, "first@example.test");

        // Act
        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Profiles.ConfirmEmailChangeAsync(user.Id, "second@example.test", "123456"));

        // Assert
        Assert.Equal(ErrorCodes.InvalidCode, ex.Code);
    }

    [Fact]
    public async Task EmailChange_AddressTakenByOtherUser_RejectedBeforeSending()
    {
        // Arrange
        var user = await AddUserWithEmailAsync();
        await AddUserWithEmailAsync("+380501112233", "taken@example.test");

        // Act
        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Profiles.UpdateAsync(user.Id, user.Name, "taken@example.test", "uk"));

        // Assert
        Assert.Equal(ErrorCodes.EmailTaken, ex.Code);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Email), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task EmailChange_EmptyEmail_RemovedImmediately()
    {
        var user = await AddUserWithEmailAsync();

        var result = await _t.Profiles.UpdateAsync(user.Id, user.Name, "  ", "uk");

        Assert.Null(result.PendingEmail);
        await using var fresh = _t.NewContext();
        Assert.Null((await fresh.Users.SingleAsync()).Email);
    }

    // ---------- GDPR: вивантаження ----------

    private async Task<FinancialTransaction> AddTransactionAsync(User user, decimal amount, string description)
    {
        var tx = new FinancialTransaction
        {
            UserId = user.Id, Type = TransactionType.TopUp, Amount = amount, MoneyAmount = amount, BalanceAfter = amount,
            Status = TransactionStatus.Completed, Description = description, CreatedAt = _t.Now,
        };
        _t.Db.Transactions.Add(tx);
        await _t.Db.SaveChangesAsync();
        return tx;
    }

    [Fact]
    public async Task Export_ContainsOwnDataOnly_WithoutHashes()
    {
        // Arrange
        var me = await AddUserWithEmailAsync();
        var other = await AddUserWithEmailAsync("+380501112233", "other@example.test");
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(me, tariff);
        await _t.AddActiveSubscriptionAsync(other, tariff);
        await AddTransactionAsync(me, 100m, "Моє поповнення");
        await AddTransactionAsync(other, 999m, "Чуже поповнення");
        await _t.Support.CreateTicketAsync(me.Id, TicketType.Billing, "Моє питання", "Деталі мого питання", Actor.Of(me));
        await _t.Support.CreateTicketAsync(other.Id, TicketType.Billing, "Чуже питання", "Деталі чужого питання", Actor.Of(other));

        // Act
        var export = await _t.Privacy.ExportAsync(me.Id);
        var json = System.Text.Encoding.UTF8.GetString(PrivacyService.ToJson(export));

        // Assert
        Assert.Equal(me.Phone, export.Profile.Phone);
        Assert.Single(export.Subscriptions);
        Assert.Equal("Моє поповнення", Assert.Single(export.Transactions).Description);
        Assert.Equal("Моє питання", Assert.Single(export.Tickets).Subject);
        Assert.Contains("Моє поповнення", json);           // кирилиця не екранується
        Assert.DoesNotContain("other@example.test", json);
        Assert.DoesNotContain("Чуже", json);
        Assert.DoesNotContain("+380501112233", json);
        Assert.DoesNotContain(me.PasswordHash, json);
        Assert.DoesNotContain("PasswordHash", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("Profile").ValueKind);
    }

    // ---------- GDPR: видалення ----------

    [Fact]
    public async Task Delete_AnonymizesKeepsTransactionsAndBlocksLogin()
    {
        // Arrange
        var me = await AddUserWithEmailAsync();
        var stamp = me.SecurityStamp;
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(me, tariff);
        var tx = await AddTransactionAsync(me, 100m, "Поповнення");
        await _t.Auth.RequestCodeAsync(me.Phone, OtpPurpose.Login);

        // Act
        await _t.Privacy.DeleteAccountAsync(me.Id, "Test12345", "видалити");

        // Assert
        await using var fresh = _t.NewContext();
        var saved = await fresh.Users.SingleAsync();
        Assert.Equal(PrivacyService.DeletedName, saved.Name);
        Assert.Null(saved.Email);
        Assert.Null(saved.BirthDate);
        Assert.Equal(PhoneNumber.DeletedPlaceholder(me.Id), saved.Phone);
        Assert.True(saved.IsBlocked);
        Assert.NotEqual(stamp, saved.SecurityStamp);
        Assert.Equal(tx.Id, (await fresh.Transactions.SingleAsync()).Id);
        Assert.Equal(SubscriptionStatus.Cancelled, (await fresh.Subscriptions.SingleAsync()).Status);
        Assert.False(await fresh.OtpCodes.AnyAsync());
        Assert.False(await fresh.Notifications.AnyAsync(n => n.UserId == me.Id));
        Assert.Contains(await fresh.Audit.ToListAsync(), a => a.Action == Billing.Core.Administration.AuditActions.AccountDeleted);

        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithPasswordAsync("+380671112233", "Test12345"));
        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithPasswordAsync("olena@example.test", "Test12345"));
    }

    [Fact]
    public async Task Delete_PhoneBecomesFree_ForNewRegistration()
    {
        // Arrange
        var me = await _t.AddUserAsync();
        await _t.Privacy.DeleteAccountAsync(me.Id, "Test12345", "DELETE");

        // Act
        await _t.Auth.RequestCodeAsync("+380671112233", OtpPurpose.Register);
        var fresh = await _t.Auth.RegisterAsync("+380671112233", "123456", "Secret123", "Новий Власник");

        // Assert
        Assert.NotEqual(me.Id, fresh.Id);
    }

    [Theory]
    [InlineData("Wrong1234", "ВИДАЛИТИ", ErrorCodes.InvalidCredentials)]
    [InlineData("Test12345", "", ErrorCodes.ConfirmationRequired)]
    [InlineData("Test12345", "так", ErrorCodes.ConfirmationRequired)]
    public async Task Delete_WithoutPasswordOrConfirmation_RejectedAndNothingChanged(string password, string confirmation, string code)
    {
        // Arrange
        var me = await _t.AddUserAsync();

        // Act
        var ex = await Assert.ThrowsAnyAsync<BillingException>(() => _t.Privacy.DeleteAccountAsync(me.Id, password, confirmation));

        // Assert
        Assert.Equal(code, ex.Code);
        await using var fresh = _t.NewContext();
        var saved = await fresh.Users.SingleAsync();
        Assert.Equal(("+380671112233", false), (saved.Phone, saved.IsBlocked));
    }

    [Fact]
    public async Task Delete_StaffAccount_NotAllowed()
    {
        var admin = await _t.AddUserAsync("+380509990000", role: UserRole.Admin);

        var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Privacy.DeleteAccountAsync(admin.Id, "Test12345", "ВИДАЛИТИ"));

        Assert.Equal(ErrorCodes.DeletionNotAllowed, ex.Code);
    }
}
