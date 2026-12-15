using Billing.Core.Accounts;

namespace Billing.Core.Tariffs;

/// <summary>На що орієнтований тариф — використовується фільтром каталогу.</summary>
public enum TariffFocus { Balanced = 0, Internet = 1, Calls = 2 }

public class Tariff
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Абонплата за період (30 днів), грн.</summary>
    public decimal MonthlyPrice { get; set; }
    public int MinutesIncluded { get; set; }
    public int SmsIncluded { get; set; }
    public int DataMbIncluded { get; set; }
    /// <summary>Ціна 1 МБ поза пакетом; 0 — позапакетний інтернет заборонено.</summary>
    public decimal ExtraMbPrice { get; set; }
    public decimal ExtraMinutePrice { get; set; }
    public decimal ExtraSmsPrice { get; set; }
    public decimal RoamingMbPrice { get; set; }
    public TariffFocus Focus { get; set; }
    /// <summary>null — для всіх категорій.</summary>
    public SubscriberCategory? TargetCategory { get; set; }
    /// <summary>null — для передплати й контракту; інакше лише для вказаного типу розрахунків.</summary>
    public AccountType? AccountType { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Номер версії; збільшується при кожному редагуванні (FR 1.1.4).</summary>
    public int Version { get; set; } = 1;
    public DateTime EffectiveFrom { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Доступність для абонента; accountType = null — тип розрахунків не перевіряється.</summary>
    public bool IsAvailableFor(SubscriberCategory category, AccountType? accountType = null) =>
        IsActive && (TargetCategory is null || TargetCategory == category)
        && (AccountType is null || accountType is null || AccountType == accountType);
}

public enum SubscriptionStatus { PendingPayment = 0, Active = 1, Scheduled = 2, Archived = 3, Cancelled = 4 }

/// <summary>Підключення тарифу абонентом. Зберігає знімок версії та ціни (NFR-R-3).</summary>
public class Subscription
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public int TariffId { get; set; }
    public Tariff? Tariff { get; set; }
    public int TariffVersion { get; set; }
    public string TariffName { get; set; } = "";
    public decimal Price { get; set; }
    public SubscriptionStatus Status { get; set; }
    public bool AutoRenew { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? StartAt { get; set; }
    public DateTime? EndAt { get; set; }
}

/// <summary>Налаштування системи у форматі ключ-значення (категорії, ліміти, повноваження).</summary>
public class SystemSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
