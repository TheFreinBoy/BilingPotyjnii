using Billing.Core.Billing;
using Billing.Core.Payments;

namespace Billing.Core.Bonuses;

public enum BonusType { Cashback = 0, Promo = 1, Welcome = 2 }

public enum BonusStatus { Active = 0, Cancelled = 1 }

/// <summary>Окреме нарахування бонусів зі строком дії. 1 бал = 1 грн при оплаті.</summary>
public class BonusEntry
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public BonusType Type { get; set; }
    public decimal Amount { get; set; }
    public decimal Remaining { get; set; }
    public BonusStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    /// <summary>Фінансова транзакція, за яку нараховано бонус (для каскадного скасування).</summary>
    public int? SourceTransactionId { get; set; }
    public FinancialTransaction? SourceTransaction { get; set; }
    public string Note { get; set; } = "";

    public bool IsAvailable(DateTime now) => Status == BonusStatus.Active && Remaining > 0 && ExpiresAt > now;
}

public enum BonusMovementReason { Accrual = 0, Spend = 1, Exchange = 2, Cancel = 3 }

/// <summary>Рух по бонусному рахунку — історія нарахувань і списань.</summary>
public class BonusMovement
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int? BonusEntryId { get; set; }
    public decimal Delta { get; set; }
    public BonusMovementReason Reason { get; set; }
    public int? RelatedTransactionId { get; set; }
    public FinancialTransaction? RelatedTransaction { get; set; }
    public BonusEntry? BonusEntry { get; set; }
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>Акція програми лояльності: кешбек за поповнення від порогу.</summary>
public class BonusPromotion
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal MinTopUp { get; set; }
    public decimal Percent { get; set; }
    public int ValidDays { get; set; } = 30;
    public bool IsActive { get; set; } = true;
}

/// <summary>Пропозиція обміну балів на пакет послуг.</summary>
public class BonusExchangeOffer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal CostPoints { get; set; }
    public PackageKind PackageKind { get; set; }
    public int PackageAmount { get; set; }
    public int ValidDays { get; set; } = 30;
    public bool IsActive { get; set; } = true;
}
