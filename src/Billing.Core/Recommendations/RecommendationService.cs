using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Recommendations;

/// <summary>Рекомендований тариф. <see cref="Reasons"/> — ключі + аргументи для локалізації, <see cref="Reason"/> — український текст для журналів.</summary>
public sealed record Recommendation(Tariff Tariff, CostBreakdown Cost, decimal? Savings, IReadOnlyList<ReasonPart> Reasons, bool IsCurrent)
{
    public string Reason => ReasonPart.Join(Reasons);
}

/// <summary>Рекомендації та симулятор тарифів (FR 2.3.1, 2.3.2, 2.3.4).</summary>
public sealed class RecommendationService(IBillingDb db, NotificationService notifications, TimeProvider clock)
{
    public const int Count = 3;

    /// <summary>Профіль за останні 30 днів; без історії — 80 % пакетів поточного тарифу.</summary>
    public async Task<UsageProfile> ProfileAsync(int userId, CancellationToken ct = default)
    {
        var since = clock.Now().AddDays(-30);
        var usage = await db.Usage.Where(u => u.UserId == userId && u.OccurredAt >= since).ToListAsync(ct);
        if (usage.Count > 0)
            return new UsageProfile(
                usage.Where(u => u.Kind == UsageKind.Data).Sum(u => u.Amount),
                usage.Where(u => u.Kind == UsageKind.Voice).Sum(u => u.Amount),
                usage.Where(u => u.Kind == UsageKind.Sms).Sum(u => u.Amount),
                usage.Where(u => u.Kind == UsageKind.RoamingData).Sum(u => u.Amount));
        var active = await db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Active, ct);
        return active?.Tariff is { } t
            ? new UsageProfile(t.DataMbIncluded * 8 / 10, t.MinutesIncluded * 8 / 10, t.SmsIncluded * 8 / 10, 0)
            : new UsageProfile(5 * 1024, 200, 20, 0);
    }

    public static void Validate(UsageProfile p)
    {
        if (p.DataMb < 0 || p.Minutes < 0 || p.Sms < 0 || p.RoamingMb < 0 ||
            p.DataMb > 1_000_000 || p.Minutes > 100_000 || p.Sms > 100_000 || p.RoamingMb > 1_000_000)
            throw new ValidationException("INVALID_PROFILE", "Параметри симуляції поза допустимими межами.");
    }

    /// <summary>Рівно три найдешевші для профілю тарифи, доступні для категорії абонента.</summary>
    public async Task<IReadOnlyList<Recommendation>> RecommendAsync(int userId, UsageProfile profile, CancellationToken ct = default)
    {
        Validate(profile);
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var current = await db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Active, ct);
        var tariffs = (await db.Tariffs.Where(t => t.IsActive).ToListAsync(ct)).Where(t => t.IsAvailableFor(user.Category, user.AccountType)).ToList();
        decimal? currentCost = current?.Tariff is { } ct0 ? PriceCalculator.MonthlyCost(ct0, profile).Total : null;
        return Rank(tariffs, profile, current?.TariffId, currentCost).Take(Count).ToList();
    }

    public static IEnumerable<Recommendation> Rank(IEnumerable<Tariff> tariffs, UsageProfile profile, int? currentTariffId, decimal? currentCost) =>
        tariffs
            .Select(t => (Tariff: t, Cost: PriceCalculator.MonthlyCost(t, profile)))
            .Where(x => !x.Cost.DataBlocked)
            .OrderBy(x => x.Cost.Total).ThenByDescending(x => x.Tariff.DataMbIncluded)
            .Select(x =>
            {
                var savings = currentCost - x.Cost.Total;
                var isCurrent = x.Tariff.Id == currentTariffId;
                return new Recommendation(x.Tariff, x.Cost, savings, Explain(x.Tariff, x.Cost, profile, isCurrent ? null : savings), isCurrent);
            });

    public static IReadOnlyList<ReasonPart> Explain(Tariff t, CostBreakdown c, UsageProfile p, decimal? savings = null)
    {
        var parts = new List<ReasonPart>();
        var extras = c.ExtraData + c.ExtraVoice + c.ExtraSms;
        parts.Add(extras == 0
            ? new ReasonPart(ReasonPart.Fits, [t.DataMbIncluded / 1024.0, t.MinutesIncluded])
            : new ReasonPart(ReasonPart.Extra, [extras]));
        if (p.RoamingMb > 0) parts.Add(new ReasonPart(ReasonPart.Roaming, [c.Roaming]));
        if (t.DataMbIncluded >= p.DataMb * 2 && p.DataMb > 0) parts.Add(new ReasonPart(ReasonPart.DataReserve, []));
        if (savings > 0) parts.Add(new ReasonPart(ReasonPart.Cheaper, [savings.Value]));
        return parts;
    }

    /// <summary>
    /// Сповіщення про вигідніший тариф (FR 2.3.3): лише для доступних категорії тарифів, не частіше
    /// разу на 30 днів і не після невдалого платежу чи за від'ємного балансу.
    /// </summary>
    public async Task<int> SendBetterTariffNotificationsAsync(CancellationToken ct = default)
    {
        var now = clock.Now();
        var subs = await db.Subscriptions.Include(s => s.Tariff).Include(s => s.User)
            .Where(s => s.Status == SubscriptionStatus.Active).ToListAsync(ct);
        var tariffs = await db.Tariffs.Where(t => t.IsActive).ToListAsync(ct);
        var sent = 0;
        foreach (var sub in subs)
        {
            var user = sub.User!;
            if (user.Balance < 0) continue;
            var failedRecently = await db.PaymentAttempts.AnyAsync(a => a.Status == AttemptStatus.Failed && a.CreatedAt >= now.AddDays(-7)
                && db.Invoices.Any(i => i.Id == a.InvoiceId && i.UserId == user.Id), ct);
            if (failedRecently) continue;
            if (await db.Notifications.AnyAsync(n => n.UserId == user.Id && n.Type == NotificationTypes.BetterTariff && n.CreatedAt >= now.AddDays(-30), ct))
                continue;
            var profile = await ProfileAsync(user.Id, ct);
            var currentCost = PriceCalculator.MonthlyCost(sub.Tariff!, profile).Total;
            var best = Rank(tariffs.Where(t => t.IsAvailableFor(user.Category, user.AccountType) && t.Id != sub.TariffId), profile, sub.TariffId, currentCost).FirstOrDefault();
            if (best is null || best.Cost.Total > currentCost * 0.9m) continue;
            await notifications.NotifyAsync(user, NotificationTypes.BetterTariff, new Dictionary<string, object?>
            {
                ["tariff"] = best.Tariff.Name, ["cost"] = best.Cost.Total, ["current"] = currentCost,
                ["reason"] = ReasonPart.Join(best.Reasons, key => notifications.Localize(user.Language, key)),
            }, ct);
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}
