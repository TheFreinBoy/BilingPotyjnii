using System.Security.Cryptography;
using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Tariffs;

public enum CatalogFilter { All, Internet, Calls, Budget }

public enum ChangeMode { Immediately, NextPeriod }

public sealed record ConnectResult(Subscription Subscription, Invoice? Invoice, bool Scheduled, bool Reused);

public sealed record TariffInput(
    string Name, string Description, decimal MonthlyPrice, int MinutesIncluded, int SmsIncluded, int DataMbIncluded,
    decimal ExtraMbPrice, decimal ExtraMinutePrice, decimal ExtraSmsPrice, decimal RoamingMbPrice,
    TariffFocus Focus, SubscriberCategory? TargetCategory, DateTime? EffectiveFrom = null, AccountType? AccountType = null);

public sealed record PeriodEndResult(int Renewed, int Switched, int Failed, int Expired);

/// <summary>Каталог тарифів, підключення/зміна, автопродовження, адміністрування (FR 2.5.x, 1.1.x).</summary>
public sealed class TariffService(
    IBillingDb db,
    LedgerService ledger,
    NotificationService notifications,
    IAuditLog audit,
    TimeProvider clock)
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(30);
    public const decimal BudgetThreshold = 200m;

    // ---------- Абонент ----------

    public Task<List<Tariff>> CatalogAsync(SubscriberCategory category, CatalogFilter filter = CatalogFilter.All, CancellationToken ct = default) =>
        CatalogAsync(category, filter, null, ct);

    /// <summary>Каталог для абонента: категорія + тип розрахунків (передплата/контракт) + фільтр.</summary>
    public Task<List<Tariff>> CatalogAsync(User user, CatalogFilter filter = CatalogFilter.All, CancellationToken ct = default) =>
        CatalogAsync(user.Category, filter, user.AccountType, ct);

    public async Task<List<Tariff>> CatalogAsync(SubscriberCategory category, CatalogFilter filter, AccountType? accountType, CancellationToken ct = default)
    {
        var list = (await db.Tariffs.Where(t => t.IsActive).ToListAsync(ct))
            .Where(t => t.IsAvailableFor(category, accountType));
        list = filter switch
        {
            CatalogFilter.Internet => list.Where(t => t.Focus == TariffFocus.Internet || t.DataMbIncluded >= 20 * 1024)
                .OrderByDescending(t => t.DataMbIncluded),
            CatalogFilter.Calls => list.Where(t => t.Focus == TariffFocus.Calls || t.MinutesIncluded >= 1000)
                .OrderByDescending(t => t.MinutesIncluded),
            CatalogFilter.Budget => list.Where(t => t.MonthlyPrice <= BudgetThreshold).OrderBy(t => t.MonthlyPrice),
            _ => list.OrderBy(t => t.MonthlyPrice),
        };
        return list.ToList();
    }

    public async Task<Tariff> GetAsync(int tariffId, CancellationToken ct = default) =>
        await db.Tariffs.FindAsync([tariffId], ct) ?? throw new NotFoundException(ErrorCodes.TariffNotFound, "Тариф не знайдено.");

    public Task<Subscription?> ActiveAsync(int userId, CancellationToken ct = default) =>
        db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Active, ct);

    public Task<Subscription?> ScheduledAsync(int userId, CancellationToken ct = default) =>
        db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Scheduled, ct);

    /// <summary>Історія підключень абонента (FR 2.1.5). Записи інших абонентів недоступні.</summary>
    public async Task<List<Subscription>> HistoryAsync(int userId, DateTime? from = null, DateTime? to = null, CancellationToken ct = default)
    {
        var q = db.Subscriptions.Where(s => s.UserId == userId && s.Status != SubscriptionStatus.PendingPayment);
        if (from is not null) q = q.Where(s => (s.EndAt ?? DateTime.MaxValue) >= from);
        if (to is not null) q = q.Where(s => (s.StartAt ?? s.CreatedAt) <= to);
        return await q.OrderByDescending(s => s.StartAt ?? s.CreatedAt).ThenByDescending(s => s.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Підключення або зміна тарифу (FR 2.5.2, 2.5.3; US5, US12). Повторний запит з тим самим ключем
    /// або повторне натискання для того самого тарифу повертає вже створений інвойс.
    /// </summary>
    public async Task<ConnectResult> RequestConnectAsync(int userId, int tariffId, string idemKey,
        ChangeMode mode = ChangeMode.Immediately, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idemKey) || idemKey.Length > 64)
            throw new ValidationException("INVALID_IDEMKEY", "Некоректний ключ ідемпотентності.");
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");

        var existing = await db.Invoices.Include(i => i.Subscription)
            .FirstOrDefaultAsync(i => i.IdemKey == idemKey && i.UserId == userId, ct);
        if (existing?.Subscription is not null)
            return new ConnectResult(existing.Subscription, existing, false, true);

        var tariff = await GetAsync(tariffId, ct);
        if (!tariff.IsAvailableFor(user.Category, user.AccountType))
            throw new BillingException(ErrorCodes.TariffUnavailable, "Тариф недоступний для вашої категорії, типу рахунку або деактивований.");

        var active = await ActiveAsync(userId, ct);
        if (active?.TariffId == tariffId)
            throw new BillingException(ErrorCodes.TariffAlreadyActive, "Цей тариф уже активний.");

        var pending = await db.Invoices.Include(i => i.Subscription)
            .FirstOrDefaultAsync(i => i.UserId == userId && i.Status == InvoiceStatus.Pending
                                      && i.Purpose == InvoicePurpose.TariffActivation && i.Subscription!.TariffId == tariffId, ct);
        if (pending?.Subscription is not null && mode == ChangeMode.Immediately)
            return new ConnectResult(pending.Subscription, pending, false, true);

        var now = clock.Now();
        if (active is not null && mode == ChangeMode.NextPeriod)
        {
            foreach (var s in await db.Subscriptions.Where(s => s.UserId == userId && s.Status == SubscriptionStatus.Scheduled).ToListAsync(ct))
                s.Status = SubscriptionStatus.Cancelled;
            var scheduled = NewSubscription(user, tariff, SubscriptionStatus.Scheduled, now);
            scheduled.StartAt = active.EndAt;
            db.Subscriptions.Add(scheduled);
            audit.Record(Actor.Of(user), AuditActions.SubscriptionScheduled, nameof(Subscription), null,
                $"{active.TariffName} → {tariff.Name} з {active.EndAt:yyyy-MM-dd}");
            await notifications.NotifyAsync(user, NotificationTypes.TariffScheduled,
                new Dictionary<string, object?> { ["tariff"] = tariff.Name, ["from"] = active.EndAt }, ct);
            await db.SaveChangesAsync(ct);
            return new ConnectResult(scheduled, null, true, false);
        }

        var sub = NewSubscription(user, tariff, SubscriptionStatus.PendingPayment, now);
        var invoice = NewInvoice(user.Id, InvoicePurpose.TariffActivation, tariff.MonthlyPrice, idemKey,
            $"Підключення тарифу «{tariff.Name}»", now);
        invoice.Subscription = sub;
        db.Subscriptions.Add(sub);
        db.Invoices.Add(invoice);
        audit.Record(Actor.Of(user), AuditActions.SubscriptionRequested, nameof(Subscription), null,
            $"{tariff.Name} v{tariff.Version}, інвойс {invoice.Number}");
        await db.SaveChangesAsync(ct);
        return new ConnectResult(sub, invoice, false, false);
    }

    /// <summary>
    /// Активує оплачене підключення: попередній активний тариф архівується, щоб не було двох
    /// активних основних тарифів (FR 2.5.3). Не зберігає — викликається з платіжного сценарію.
    /// </summary>
    public async Task ActivateAsync(Subscription sub, User user, CancellationToken ct = default)
    {
        var now = clock.Now();
        var tariff = sub.Tariff ?? await GetAsync(sub.TariffId, ct);
        var others = await db.Subscriptions
            .Where(s => s.UserId == sub.UserId && s.Id != sub.Id
                        && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Scheduled))
            .ToListAsync(ct);
        foreach (var old in others)
        {
            if (old.Status == SubscriptionStatus.Active)
            {
                old.Status = SubscriptionStatus.Archived;
                old.EndAt = now;
                foreach (var p in await db.Packages.Where(p => p.SubscriptionId == old.Id && p.ExpiresAt > now).ToListAsync(ct))
                    p.ExpiresAt = now;
            }
            else old.Status = SubscriptionStatus.Cancelled;
        }
        foreach (var inv in await db.Invoices.Where(i => i.UserId == sub.UserId && i.Status == InvoiceStatus.Pending
                                                        && i.Purpose == InvoicePurpose.TariffActivation
                                                        && i.SubscriptionId != sub.Id && i.SubscriptionId != null).ToListAsync(ct))
            inv.Status = InvoiceStatus.Cancelled;

        sub.Status = SubscriptionStatus.Active;
        sub.StartAt = now;
        sub.EndAt = now.Add(Period);
        AddTariffPackages(sub, tariff, now, sub.EndAt.Value);
        audit.Record(Actor.Of(user), AuditActions.SubscriptionActivated, nameof(Subscription), sub.Id == 0 ? null : sub.Id,
            $"{sub.TariffName} v{sub.TariffVersion} до {sub.EndAt:yyyy-MM-dd}");
        await notifications.NotifyAsync(user, NotificationTypes.TariffActivated,
            new Dictionary<string, object?> { ["tariff"] = sub.TariffName, ["until"] = sub.EndAt }, ct);
    }

    public async Task SetAutoRenewAsync(int userId, int subscriptionId, bool enabled, CancellationToken ct = default)
    {
        var sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId && s.UserId == userId, ct)
                  ?? throw new NotFoundException(ErrorCodes.NoActiveTariff, "Підписку не знайдено.");
        if (sub.Status != SubscriptionStatus.Active)
            throw new BillingException(ErrorCodes.NoActiveTariff, "Автопродовження можна змінити лише для активного тарифу.");
        sub.AutoRenew = enabled;
        audit.Record(new Actor(userId, $"user {userId}", UserRole.Subscriber), AuditActions.AutoRenewChanged,
            nameof(Subscription), sub.Id, enabled ? "on" : "off");
        await db.SaveChangesAsync(ct);
    }

    public async Task CancelScheduledAsync(int userId, CancellationToken ct = default)
    {
        foreach (var s in await db.Subscriptions.Where(s => s.UserId == userId && s.Status == SubscriptionStatus.Scheduled).ToListAsync(ct))
            s.Status = SubscriptionStatus.Cancelled;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Джоб «Закінчення періоду» (Spec #9): перехід на запланований тариф, автопродовження
    /// за наявності коштів/бонусів, інакше — завершення тарифу зі сповіщенням.
    /// </summary>
    public async Task<PeriodEndResult> RunPeriodEndAsync(int? onlyUserId = null, CancellationToken ct = default)
    {
        var now = clock.Now();
        var q = db.Subscriptions.Include(s => s.Tariff).Include(s => s.User)
            .Where(s => s.Status == SubscriptionStatus.Active && s.EndAt <= now);
        if (onlyUserId is not null) q = q.Where(s => s.UserId == onlyUserId);
        int renewed = 0, switched = 0, failed = 0, expired = 0;

        foreach (var sub in await q.ToListAsync(ct))
        {
            var user = sub.User!;
            var scheduled = await ScheduledAsync(user.Id, ct);
            if (scheduled is not null)
            {
                var price = scheduled.Tariff!.MonthlyPrice;
                if (await TryChargeAsync(user, price, $"Перехід на тариф «{scheduled.TariffName}»", scheduled.Tariff, ct))
                {
                    scheduled.Price = price;
                    await ActivateAsync(scheduled, user, ct);
                    switched++;
                }
                else
                {
                    scheduled.Status = SubscriptionStatus.Cancelled;
                    Expire(sub, now);
                    await notifications.NotifyAsync(user, NotificationTypes.TariffRenewFailed,
                        new Dictionary<string, object?> { ["tariff"] = scheduled.TariffName, ["amount"] = price }, ct);
                    failed++;
                }
            }
            else if (sub.AutoRenew)
            {
                var tariff = sub.Tariff!;
                if (await TryChargeAsync(user, tariff.MonthlyPrice, $"Автопродовження «{tariff.Name}»", tariff, ct))
                {
                    var start = sub.EndAt!.Value;
                    sub.EndAt = start.Add(Period);
                    sub.TariffVersion = tariff.Version;
                    sub.Price = tariff.MonthlyPrice;
                    AddTariffPackages(sub, tariff, now, sub.EndAt.Value);
                    audit.Record(Actor.System("job.period_end"), AuditActions.SubscriptionRenewed, nameof(Subscription), sub.Id,
                        $"до {sub.EndAt:yyyy-MM-dd}");
                    await notifications.NotifyAsync(user, NotificationTypes.TariffRenewed,
                        new Dictionary<string, object?> { ["tariff"] = tariff.Name, ["until"] = sub.EndAt, ["amount"] = tariff.MonthlyPrice }, ct);
                    renewed++;
                }
                else
                {
                    Expire(sub, now);
                    await notifications.NotifyAsync(user, NotificationTypes.TariffRenewFailed,
                        new Dictionary<string, object?> { ["tariff"] = tariff.Name, ["amount"] = tariff.MonthlyPrice }, ct);
                    failed++;
                }
            }
            else
            {
                Expire(sub, now);
                await notifications.NotifyAsync(user, NotificationTypes.TariffExpired,
                    new Dictionary<string, object?> { ["tariff"] = sub.TariffName }, ct);
                expired++;
            }
            await db.SaveChangesAsync(ct);
        }
        return new PeriodEndResult(renewed, switched, failed, expired);
    }

    /// <summary>Для демонстрації: переносить кінець періоду активного тарифу на «зараз».</summary>
    public async Task FastForwardAsync(int userId, CancellationToken ct = default)
    {
        var sub = await ActiveAsync(userId, ct) ?? throw new BillingException(ErrorCodes.NoActiveTariff, "Немає активного тарифу.");
        sub.EndAt = clock.Now().AddSeconds(-1);
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> TryChargeAsync(User user, decimal price, string description, Tariff tariff, CancellationToken ct)
    {
        try
        {
            await ledger.ChargeAsync(user, price, description, tariff.Id, tariff.Version, null, ct);
            return true;
        }
        catch (BillingException e) when (e.Code == ErrorCodes.InsufficientFunds)
        {
            await notifications.NotifyAsync(user, NotificationTypes.ChargeFailed,
                new Dictionary<string, object?> { ["amount"] = price, ["service"] = description }, ct);
            return false;
        }
    }

    private void Expire(Subscription sub, DateTime now)
    {
        sub.Status = SubscriptionStatus.Archived;
        audit.Record(Actor.System("job.period_end"), AuditActions.SubscriptionExpired, nameof(Subscription), sub.Id, sub.TariffName);
    }

    private void AddTariffPackages(Subscription sub, Tariff tariff, DateTime now, DateTime until)
    {
        void Add(PackageKind kind, int amount, string name)
        {
            if (amount <= 0) return;
            db.Packages.Add(new ServicePackage
            {
                UserId = sub.UserId, Name = $"{tariff.Name}: {name}", Kind = kind, Source = PackageSource.Tariff,
                Total = amount, Remaining = amount, CreatedAt = now, ExpiresAt = until,
                SubscriptionId = sub.Id == 0 ? null : sub.Id,
            });
        }
        Add(PackageKind.Data, tariff.DataMbIncluded, "інтернет");
        Add(PackageKind.Voice, tariff.MinutesIncluded, "хвилини");
        Add(PackageKind.Sms, tariff.SmsIncluded, "SMS");
    }

    private static Subscription NewSubscription(User user, Tariff tariff, SubscriptionStatus status, DateTime now) => new()
    {
        UserId = user.Id, TariffId = tariff.Id, Tariff = tariff, TariffVersion = tariff.Version, TariffName = tariff.Name,
        Price = tariff.MonthlyPrice, Status = status, AutoRenew = true, CreatedAt = now,
    };

    internal static Invoice NewInvoice(int userId, InvoicePurpose purpose, decimal amount, string idemKey, string description, DateTime now) => new()
    {
        Number = $"INV-{now:yyMMdd}-{RandomNumberGenerator.GetInt32(100000, 999999)}",
        UserId = userId, Purpose = purpose, Amount = amount, Status = InvoiceStatus.Pending, IdemKey = idemKey,
        PublicToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant(),
        Description = description, CreatedAt = now,
    };

    // ---------- Адміністратор ----------

    public Task<List<Tariff>> ListAllAsync(CancellationToken ct = default) =>
        db.Tariffs.OrderByDescending(t => t.IsActive).ThenBy(t => t.MonthlyPrice).ToListAsync(ct);

    public async Task<Dictionary<int, int>> ActiveSubscriptionCountsAsync(CancellationToken ct = default) =>
        (await db.Subscriptions.Where(s => s.Status == SubscriptionStatus.Active).Select(s => s.TariffId).ToListAsync(ct))
        .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

    public static void Validate(TariffInput i)
    {
        void Fail(string m) => throw new ValidationException(ErrorCodes.InvalidTariff, m);
        if (string.IsNullOrWhiteSpace(i.Name) || i.Name.Trim().Length is < 2 or > 80) Fail("Назва тарифу: 2–80 символів.");
        if (i.MonthlyPrice < 0 || i.MonthlyPrice > 10_000 || decimal.Round(i.MonthlyPrice, 2) != i.MonthlyPrice) Fail("Ціна: від 0 до 10 000 грн, до копійок.");
        if (i.MinutesIncluded < 0 || i.SmsIncluded < 0 || i.DataMbIncluded < 0) Fail("Обсяги пакетів не можуть бути від'ємними.");
        if (i.ExtraMbPrice < 0 || i.ExtraMinutePrice < 0 || i.ExtraSmsPrice < 0 || i.RoamingMbPrice < 0) Fail("Ціни поза пакетом не можуть бути від'ємними.");
        if ((i.Description ?? "").Length > 500) Fail("Опис не довше 500 символів.");
    }

    public async Task<Tariff> CreateAsync(TariffInput input, Actor actor, CancellationToken ct = default)
    {
        Validate(input);
        var name = input.Name.Trim();
        if (await db.Tariffs.AnyAsync(t => t.IsActive && t.Name == name, ct))
            throw new ValidationException(ErrorCodes.InvalidTariff, "Активний тариф з такою назвою вже існує.");
        var now = clock.Now();
        var t = new Tariff { CreatedAt = now, Version = 1, IsActive = true };
        Apply(t, input, now);
        db.Tariffs.Add(t);
        await db.SaveChangesAsync(ct);
        audit.Record(actor, AuditActions.TariffCreated, nameof(Tariff), t.Id, $"{t.Name}, {t.MonthlyPrice} грн");
        await db.SaveChangesAsync(ct);
        return t;
    }

    /// <summary>Редагування створює нову версію; вже виконані розрахунки зберігають стару (FR 1.1.2, 1.1.4).</summary>
    public async Task<Tariff> UpdateAsync(int id, TariffInput input, Actor actor, CancellationToken ct = default)
    {
        Validate(input);
        var t = await GetAsync(id, ct);
        var name = input.Name.Trim();
        if (await db.Tariffs.AnyAsync(x => x.Id != id && x.IsActive && x.Name == name, ct))
            throw new ValidationException(ErrorCodes.InvalidTariff, "Активний тариф з такою назвою вже існує.");
        var before = $"v{t.Version}: {t.MonthlyPrice} грн, {t.DataMbIncluded} МБ, {t.MinutesIncluded} хв";
        Apply(t, input, clock.Now());
        t.Version++;
        audit.Record(actor, AuditActions.TariffUpdated, nameof(Tariff), t.Id,
            $"{before} → v{t.Version}: {t.MonthlyPrice} грн, {t.DataMbIncluded} МБ, {t.MinutesIncluded} хв; діє з {t.EffectiveFrom:yyyy-MM-dd}");
        await db.SaveChangesAsync(ct);
        return t;
    }

    /// <summary>Деактивований тариф не пропонується новим абонентам, чинні підписки працюють (FR 1.1.3).</summary>
    public async Task SetActiveAsync(int id, bool active, Actor actor, CancellationToken ct = default)
    {
        var t = await GetAsync(id, ct);
        if (t.IsActive == active) return;
        t.IsActive = active;
        t.UpdatedAt = clock.Now();
        audit.Record(actor, active ? AuditActions.TariffActivated : AuditActions.TariffDeactivated, nameof(Tariff), t.Id, t.Name);
        await db.SaveChangesAsync(ct);
    }

    private static void Apply(Tariff t, TariffInput i, DateTime now)
    {
        t.Name = i.Name.Trim();
        t.Description = (i.Description ?? "").Trim();
        t.MonthlyPrice = i.MonthlyPrice;
        t.MinutesIncluded = i.MinutesIncluded;
        t.SmsIncluded = i.SmsIncluded;
        t.DataMbIncluded = i.DataMbIncluded;
        t.ExtraMbPrice = i.ExtraMbPrice;
        t.ExtraMinutePrice = i.ExtraMinutePrice;
        t.ExtraSmsPrice = i.ExtraSmsPrice;
        t.RoamingMbPrice = i.RoamingMbPrice;
        t.Focus = i.Focus;
        t.TargetCategory = i.TargetCategory;
        t.AccountType = i.AccountType;
        t.EffectiveFrom = i.EffectiveFrom?.ToUniversalTime() ?? now;
        t.UpdatedAt = now;
    }
}
