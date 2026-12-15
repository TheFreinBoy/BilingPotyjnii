using Billing.Core.Accounts;

namespace Billing.Core.Billing;

public enum UsageKind { Data = 0, Voice = 1, Sms = 2, RoamingData = 3 }

public enum PackageKind { Data = 0, Voice = 1, Sms = 2 }

public enum PackageSource { Tariff = 0, Bonus = 1, Addon = 2, Promo = 3 }

/// <summary>Пакет послуг: обсяг МБ / хвилин / SMS зі строком дії.</summary>
public class ServicePackage
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public PackageKind Kind { get; set; }
    public PackageSource Source { get; set; }
    public int Total { get; set; }
    public int Remaining { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public int? SubscriptionId { get; set; }

    public bool IsUsable(DateTime now) => Remaining > 0 && ExpiresAt > now;
    /// <summary>Бонусні та промо-пакети належать до джерела «Бонуси» в правилах тарифікації.</summary>
    public bool IsBonusResource => Source is PackageSource.Bonus or PackageSource.Promo;
}

public enum UsageSource { Network = 0, Import = 1, Manual = 2 }

/// <summary>Факт споживання послуги та звідки його оплачено.</summary>
public class UsageRecord
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public UsageKind Kind { get; set; }
    public int Amount { get; set; }
    public int FromPackages { get; set; }
    public decimal MoneyCharged { get; set; }
    public UsageSource Source { get; set; }
    public string Details { get; set; } = "";
    public DateTime OccurredAt { get; set; }
}

/// <summary>Джерело списання в правилах пріоритетів тарифікації (Spec #21).</summary>
public enum ChargingSource { Bonus = 0, Package = 1, MainBalance = 2 }

public class ChargingRule
{
    public int Id { get; set; }
    public ChargingSource Source { get; set; }
    public int Priority { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>Місячний і добовий ліміти інтернет-трафіку абонента (Spec #17). 0 — ліміт вимкнено.</summary>
public class TrafficLimit
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int MonthlyLimitMb { get; set; }
    public int DailyLimitMb { get; set; }
    /// <summary>Доба (yyyy-MM-dd, UTC), за яку вже надіслано попередження 80 % / повідомлення про вичерпання.</summary>
    public string? DailyWarningSentFor { get; set; }
    public string? DailyExceededSentFor { get; set; }
    /// <summary>Місяць (yyyy-MM), за який уже надіслано попередження 80 %.</summary>
    public string? WarningSentFor { get; set; }
    public string? ExceededSentFor { get; set; }
}

/// <summary>Додатковий пакет, що купується за гроші (оплата через Split Billing).</summary>
public class AddonOffer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public PackageKind Kind { get; set; }
    public int Amount { get; set; }
    public decimal Price { get; set; }
    public int ValidDays { get; set; } = 30;
    public bool IsActive { get; set; } = true;
}
