using System.Globalization;
using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Tariffs;

public static class SettingKeys
{
    public const string YouthMaxAge = "category.youth_max_age";
    public const string SeniorMinAge = "category.senior_min_age";
    public const string DefaultMonthlyLimitMb = "limit.default_monthly_mb";
    public const string SupportRefundCap = "support.refund_cap";
}

/// <summary>Системні налаштування з типізованими значеннями за замовчуванням.</summary>
public sealed class SettingsService(IBillingDb db, IAuditLog audit, TimeProvider clock)
{
    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        [SettingKeys.YouthMaxAge] = "25",
        [SettingKeys.SeniorMinAge] = "60",
        [SettingKeys.DefaultMonthlyLimitMb] = "0",
        [SettingKeys.SupportRefundCap] = "500",
        // Демо-курси симульованого крипто-провайдера, грн за 1 одиницю (Payments.CryptoPaymentService).
        ["crypto.rate.usdt"] = "41.5",
        ["crypto.rate.btc"] = "4200000",
        ["crypto.rate.eth"] = "150000",
    };

    public async Task<string> GetAsync(string key, CancellationToken ct = default)
    {
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
        return s?.Value ?? Defaults.GetValueOrDefault(key, "");
    }

    public async Task<int> GetIntAsync(string key, CancellationToken ct = default) =>
        int.TryParse(await GetAsync(key, ct), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public async Task<decimal> GetDecimalAsync(string key, CancellationToken ct = default) =>
        decimal.TryParse(await GetAsync(key, ct), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public async Task SetAsync(string key, string value, Actor actor, CancellationToken ct = default)
    {
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
        var old = s?.Value ?? Defaults.GetValueOrDefault(key, "");
        if (s is null) db.Settings.Add(new SystemSetting { Key = key, Value = value });
        else s.Value = value;
        audit.Record(actor, AuditActions.SettingsChanged, nameof(SystemSetting), key, $"{old} → {value}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Змінює вікові пороги категорій з перевіркою перекриття (FR 1.2.1, 1.2.2) і перераховує категорії.</summary>
    public async Task SetCategoryThresholdsAsync(int youthMaxAge, int seniorMinAge, Actor actor, CancellationToken ct = default)
    {
        CategoryPolicy.ValidateThresholds(youthMaxAge, seniorMinAge);
        foreach (var (key, value) in new[] { (SettingKeys.YouthMaxAge, youthMaxAge), (SettingKeys.SeniorMinAge, seniorMinAge) })
        {
            var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
            if (s is null) db.Settings.Add(new SystemSetting { Key = key, Value = value.ToString(CultureInfo.InvariantCulture) });
            else s.Value = value.ToString(CultureInfo.InvariantCulture);
        }
        var today = DateOnly.FromDateTime(clock.Now());
        foreach (var u in await db.Users.Where(u => u.Role == UserRole.Subscriber && u.BirthDate != null).ToListAsync(ct))
            u.Category = CategoryPolicy.Determine(u.BirthDate, today, youthMaxAge, seniorMinAge);
        audit.Record(actor, AuditActions.SettingsChanged, nameof(SystemSetting), "category",
            $"youth ≤ {youthMaxAge}, senior ≥ {seniorMinAge}");
        await db.SaveChangesAsync(ct);
    }

    public async Task<SubscriberCategory> CategoryForAsync(DateOnly? birthDate, CancellationToken ct = default) =>
        CategoryPolicy.Determine(birthDate, DateOnly.FromDateTime(clock.Now()),
            await GetIntAsync(SettingKeys.YouthMaxAge, ct), await GetIntAsync(SettingKeys.SeniorMinAge, ct));
}
