using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Tariffs;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Billing.Tests.Integration;

/// <summary>Профіль, налаштування, імпорт CDR, адмін-звіти, центр сповіщень.</summary>
public sealed class ServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Actor _admin = new(999, "admin", UserRole.Admin);

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Profile_Update_SavedAndAudited_NewEmailPendingConfirmation()
    {
        var user = await _t.AddUserAsync();

        var result = await _t.Profiles.UpdateAsync(user.Id, "  Олена  ", "Olena@Mail.com", "en");

        Assert.Equal("olena@mail.com", result.PendingEmail);
        await using var fresh = _t.NewContext();
        var saved = await fresh.Users.SingleAsync();
        Assert.Equal(("Олена", null, "en"), (saved.Name, saved.Email, saved.Language));
        Assert.Contains("language=en", (await fresh.Audit.SingleAsync()).Details);
    }

    [Theory]
    [InlineData("A", null, "uk")]
    [InlineData("Олена", null, "de")]
    public async Task Profile_InvalidInput_Rejected(string name, string? email, string lang)
    {
        var user = await _t.AddUserAsync();

        await Assert.ThrowsAsync<ValidationException>(() => _t.Profiles.UpdateAsync(user.Id, name, email, lang));
    }

    [Fact]
    public async Task Profile_ChangePassword_WrongCurrentRejected_CorrectChangesStamp()
    {
        var user = await _t.AddUserAsync();
        var stamp = user.SecurityStamp;

        await Assert.ThrowsAsync<BillingException>(() => _t.Profiles.ChangePasswordAsync(user.Id, "wrong", "NewPass123"));
        await _t.Profiles.ChangePasswordAsync(user.Id, "Test12345", "NewPass123");

        Assert.True(PasswordHasher.Verify("NewPass123", user.PasswordHash));
        Assert.NotEqual(stamp, user.SecurityStamp);
    }

    [Fact]
    public async Task Settings_Thresholds_ValidatedAndUsedForCategory()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _t.Settings.SetCategoryThresholdsAsync(70, 60, _admin));

        await _t.Settings.SetCategoryThresholdsAsync(30, 65, _admin);

        Assert.Equal(SubscriberCategory.Youth, await _t.Settings.CategoryForAsync(new DateOnly(1998, 1, 1)));
        Assert.Equal(SubscriberCategory.Standard, await _t.Settings.CategoryForAsync(new DateOnly(1962, 1, 1)));
        Assert.Equal(30, await _t.Settings.GetIntAsync(SettingKeys.YouthMaxAge));
    }

    [Fact]
    public async Task ImportCsv_MixedRows_CountsAppliedDeniedAndErrors()
    {
        var user = await _t.AddUserAsync(balance: 0);
        await _t.AddPackageAsync(user, 100, 10);
        var csv = """
                  phone;kind;amount
                  # коментар
                  +380671112233;Data;60
                  +380671112233;Data;60
                  +380671112233;Teleport;1
                  """;

        var result = await _t.Billing.ImportUsageCsvAsync(csv, _admin);

        Assert.Equal(3, result.Total);
        Assert.Equal(1, result.Applied);
        Assert.Equal(1, result.Denied);
        Assert.Single(result.Errors); // лише некоректний рядок; відхилені тарифікацією рахуються в Denied
    }

    [Fact]
    public async Task ImportCsv_HeaderOnly_Rejected()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _t.Billing.ImportUsageCsvAsync("phone;kind;amount\n", _admin));
    }

    [Fact]
    public async Task Overview_ShowsBalanceBonusesAndActiveTariff()
    {
        var user = await _t.AddUserAsync(balance: 140);
        var tariff = await _t.AddTariffAsync();
        await _t.AddActiveSubscriptionAsync(user, tariff);
        _t.Bonuses.Grant(user, Billing.Core.Bonuses.BonusType.Promo, 35m, 30, "промо");
        await _t.Db.SaveChangesAsync();

        var o = await _t.Billing.OverviewAsync(user.Id);

        Assert.Equal(140m, o.User.Balance);
        Assert.Equal(35m, o.BonusBalance);
        Assert.Equal(tariff.Name, o.Active!.TariffName);
    }

    [Theory]
    [InlineData(ReportType.Revenue)]
    [InlineData(ReportType.Tariffs)]
    [InlineData(ReportType.Channels)]
    [InlineData(ReportType.Transactions)]
    public async Task BuildReport_AllTypes_ProduceExportableTable(ReportType type)
    {
        var user = await _t.AddUserAsync();
        _t.Db.Transactions.Add(new Billing.Core.Payments.FinancialTransaction
        {
            UserId = user.Id, Type = Billing.Core.Payments.TransactionType.TopUp, Channel = Billing.Core.Payments.PaymentChannel.Card,
            Amount = 100, MoneyAmount = 100, CreatedAt = _t.Now, Description = "tx",
        });
        await _t.Db.SaveChangesAsync();

        var table = await _t.Admin.BuildReportAsync(type, _t.Now.AddDays(-1), _t.Now.AddDays(1));

        Assert.NotEmpty(table.Columns);
        Assert.NotEmpty(TableExport.ToCsv(table));
    }

    [Fact]
    public async Task BuildReport_InvalidPeriod_Rejected()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _t.Admin.BuildReportAsync(ReportType.Revenue, _t.Now, _t.Now));
        await Assert.ThrowsAsync<ValidationException>(() => _t.Admin.BuildReportAsync(ReportType.Revenue, _t.Now.AddDays(-400), _t.Now));
    }

    [Fact]
    public async Task BlockSubscriber_LoginDenied()
    {
        var user = await _t.AddUserAsync();

        await _t.Admin.SetBlockedAsync(user.Id, true, _admin);

        await Assert.ThrowsAsync<BillingException>(() => _t.Auth.LoginWithPasswordAsync(user.Phone, "Test12345"));
    }

    [Fact]
    public async Task NotificationCenter_UnreadCountAndMarkAllRead()
    {
        var user = await _t.AddUserAsync();
        await _t.Notifications.NotifyAsync(user, "topup", new Dictionary<string, object?> { ["amount"] = 100m });
        await _t.Notifications.NotifyAsync(user, "topup", new Dictionary<string, object?> { ["amount"] = 50m });
        await _t.Db.SaveChangesAsync();

        Assert.Equal(2, await _t.Center.UnreadCountAsync(user.Id));
        await _t.Center.MarkAllReadAsync(user.Id);

        Assert.Equal(0, await _t.Center.UnreadCountAsync(user.Id));
        Assert.Equal(2, (await _t.Center.ListAsync(user.Id)).Count);
    }
}
