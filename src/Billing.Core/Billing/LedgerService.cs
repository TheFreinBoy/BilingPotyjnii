using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Payments;

namespace Billing.Core.Billing;

/// <summary>
/// Списання за послуги через Split Billing (бонуси → основний баланс за правилами пріоритетів).
/// Не викликає SaveChanges: операція фіксується атомарно разом з бізнес-сценарієм викликача.
/// </summary>
public sealed class LedgerService(IBillingDb db, BonusService bonuses, ChargingRulesService rules, IAuditLog audit, TimeProvider clock)
{
    public async Task<SplitResult> PreviewAsync(User user, decimal cost, CancellationToken ct = default) =>
        SplitBilling.Split(cost, await bonuses.AvailableAsync(user.Id, ct), user.AvailableFunds, await rules.GetOrderAsync(ct));

    public async Task<FinancialTransaction> ChargeAsync(User user, decimal cost, string description,
        int? tariffId = null, int? tariffVersion = null, int? invoiceId = null, CancellationToken ct = default)
    {
        if (cost < 0 || decimal.Round(cost, 2) != cost)
            throw new ValidationException(ErrorCodes.InvalidAmount, "Некоректна вартість послуги.");
        var split = await PreviewAsync(user, cost, ct);
        if (!split.Success)
            throw new BillingException(ErrorCodes.InsufficientFunds,
                $"Недостатньо коштів: потрібно {Money.Format(cost)}, бракує {Money.Format(split.Shortage)}.");

        user.Balance -= split.FromMain;
        var tx = new FinancialTransaction
        {
            UserId = user.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = cost,
            MoneyAmount = split.FromMain, BonusAmount = split.FromBonus, BalanceAfter = user.Balance,
            Status = TransactionStatus.Completed, InvoiceId = invoiceId, TariffId = tariffId, TariffVersion = tariffVersion,
            Description = description, CreatedAt = clock.Now(),
        };
        db.Transactions.Add(tx);
        await bonuses.SpendAsync(user.Id, split.FromBonus, BonusMovementReason.Spend, description, tx, ct);
        audit.Record(Actor.System("billing"), AuditActions.Charge, nameof(FinancialTransaction), null,
            $"user {user.Id}: {description}; бонуси {split.FromBonus}, гроші {split.FromMain}");
        return tx;
    }
}
