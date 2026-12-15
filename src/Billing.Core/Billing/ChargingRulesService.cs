using Billing.Core.Administration;
using Billing.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Billing;

public sealed record ChargingRuleInput(ChargingSource Source, int Priority, bool Enabled);

/// <summary>Правила пріоритетів тарифікації (Spec #21): порядок джерел списання.</summary>
public sealed class ChargingRulesService(IBillingDb db, IAuditLog audit)
{
    public async Task<List<ChargingRule>> ListAsync(CancellationToken ct = default)
    {
        var rules = await db.ChargingRules.OrderBy(r => r.Priority).ToListAsync(ct);
        if (rules.Count == 0)
            rules = SplitBilling.DefaultOrder.Select((s, i) => new ChargingRule { Source = s, Priority = i + 1, Enabled = true }).ToList();
        return rules;
    }

    /// <summary>Активний порядок джерел (вимкнені джерела не використовуються).</summary>
    public async Task<IReadOnlyList<ChargingSource>> GetOrderAsync(CancellationToken ct = default) =>
        (await ListAsync(ct)).Where(r => r.Enabled).OrderBy(r => r.Priority).Select(r => r.Source).ToList();

    public async Task UpdateAsync(IReadOnlyList<ChargingRuleInput> input, Actor actor, CancellationToken ct = default)
    {
        var sources = input.Select(i => i.Source).ToList();
        if (sources.Count != 3 || sources.Distinct().Count() != 3)
            throw new ValidationException(ErrorCodes.InvalidSettings, "Кожне джерело має бути вказане рівно один раз.");
        if (input.Select(i => i.Priority).Distinct().Count() != 3)
            throw new ValidationException(ErrorCodes.InvalidSettings, "Пріоритети не можуть повторюватися.");
        if (!input.Any(i => i.Enabled && i.Source == ChargingSource.MainBalance) && !input.Any(i => i.Enabled && i.Source == ChargingSource.Package))
            throw new ValidationException(ErrorCodes.InvalidSettings, "Має бути увімкнено основний баланс або пакети.");

        var before = string.Join(" → ", (await GetOrderAsync(ct)));
        var existing = await db.ChargingRules.ToListAsync(ct);
        db.ChargingRules.RemoveRange(existing);
        foreach (var i in input.OrderBy(i => i.Priority))
            db.ChargingRules.Add(new ChargingRule { Source = i.Source, Priority = i.Priority, Enabled = i.Enabled });
        var after = string.Join(" → ", input.Where(i => i.Enabled).OrderBy(i => i.Priority).Select(i => i.Source));
        audit.Record(actor, AuditActions.RulesChanged, nameof(ChargingRule), null, $"{before}  ⇒  {after}");
        await db.SaveChangesAsync(ct);
    }
}
