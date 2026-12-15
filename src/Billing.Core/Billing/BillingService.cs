using System.Globalization;
using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Billing;

public sealed record Remaining(int DataMb, int Minutes, int Sms);

/// <summary>Стан місячного (LimitMb) і добового (DailyLimitMb) лімітів трафіку; 0 — ліміт вимкнено.</summary>
public sealed record LimitInfo(int LimitMb, int UsedMb, LimitStatus Status, int Percent,
    int DailyLimitMb = 0, int UsedTodayMb = 0, LimitStatus DailyStatus = LimitStatus.Normal, int DailyPercent = 0)
{
    public bool Enabled => LimitMb > 0;
    public bool DailyEnabled => DailyLimitMb > 0;
}

/// <summary>Дані головного екрана кабінету (FR 2.1.4).</summary>
public sealed record SubscriberOverview(
    User User,
    Subscription? Active,
    Subscription? Scheduled,
    Remaining Remaining,
    IReadOnlyList<ServicePackage> Packages,
    decimal BonusBalance,
    LimitInfo Limit,
    int PendingInvoices,
    int UnreadNotifications);

public sealed record UsageRequest(string Phone, UsageKind Kind, int Amount, UsageSource Source = UsageSource.Network, string Details = "");

public sealed record UsageResponse(
    bool Allowed,
    string Code,
    string Message,
    IReadOnlyList<PackageDeduction> Deductions,
    int FromPackages,
    decimal MoneyCharged,
    decimal BalanceAfter,
    LimitStatus? LimitStatus);

public sealed record ImportResult(int Total, int Applied, int Denied, IReadOnlyList<string> Errors);

/// <summary>Білінг-ядро: баланси, залишки, тарифікація споживання, ліміти (Billing).</summary>
public sealed class BillingService(
    IBillingDb db,
    LedgerService ledger,
    BonusService bonuses,
    ChargingRulesService rules,
    NotificationService notifications,
    IAuditLog audit,
    TimeProvider clock)
{
    public async Task<SubscriberOverview> OverviewAsync(int userId, CancellationToken ct = default)
    {
        var now = clock.Now();
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var active = await db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Active, ct);
        var scheduled = await db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Status == SubscriptionStatus.Scheduled, ct);
        var packages = await ActivePackagesAsync(userId, ct);
        var remaining = new Remaining(
            packages.Where(p => p.Kind == PackageKind.Data).Sum(p => p.Remaining),
            packages.Where(p => p.Kind == PackageKind.Voice).Sum(p => p.Remaining),
            packages.Where(p => p.Kind == PackageKind.Sms).Sum(p => p.Remaining));
        var pending = await db.Invoices.CountAsync(i => i.UserId == userId && i.Status == InvoiceStatus.Pending, ct);
        var unread = await db.Notifications.CountAsync(n => n.UserId == userId && n.Channel == NotificationChannel.InApp && n.ReadAt == null, ct);
        return new SubscriberOverview(user, active, scheduled, remaining, packages,
            await bonuses.AvailableAsync(userId, ct), await GetLimitAsync(userId, ct), pending, unread);
    }

    /// <summary>Активні пакети в порядку використання: найближча дата завершення першою (FR 2.6.5).</summary>
    public async Task<List<ServicePackage>> ActivePackagesAsync(int userId, CancellationToken ct = default)
    {
        var now = clock.Now();
        return await db.Packages
            .Where(p => p.UserId == userId && p.Remaining > 0 && p.ExpiresAt > now)
            .OrderBy(p => p.ExpiresAt).ThenBy(p => p.Id)
            .ToListAsync(ct);
    }

    public Task<List<UsageRecord>> UsageHistoryAsync(int userId, int days = 30, CancellationToken ct = default)
    {
        var since = clock.Now().AddDays(-days);
        return db.Usage.Where(u => u.UserId == userId && u.OccurredAt >= since)
            .OrderByDescending(u => u.OccurredAt).ThenByDescending(u => u.Id).Take(300).ToListAsync(ct);
    }

    // ---------- Ліміти (US19 / Spec #17) ----------

    public async Task<int> UsedDataThisMonthAsync(int userId, CancellationToken ct = default)
    {
        var start = ClockExtensions.MonthStart(clock.Now());
        return await db.Usage.Where(u => u.UserId == userId && u.Kind == UsageKind.Data && u.OccurredAt >= start)
            .SumAsync(u => u.Amount, ct);
    }

    public async Task<int> UsedDataTodayAsync(int userId, CancellationToken ct = default)
    {
        var start = ClockExtensions.DayStart(clock.Now());
        return await db.Usage.Where(u => u.UserId == userId && u.Kind == UsageKind.Data && u.OccurredAt >= start)
            .SumAsync(u => u.Amount, ct);
    }

    public async Task<LimitInfo> GetLimitAsync(int userId, CancellationToken ct = default)
    {
        var limit = await db.TrafficLimits.FirstOrDefaultAsync(l => l.UserId == userId, ct);
        var used = await UsedDataThisMonthAsync(userId, ct);
        var today = await UsedDataTodayAsync(userId, ct);
        var monthly = limit?.MonthlyLimitMb ?? 0;
        var daily = limit?.DailyLimitMb ?? 0;
        return new LimitInfo(
            monthly, used, monthly > 0 ? LimitPolicy.GetStatus(used, monthly) : LimitStatus.Normal,
            monthly > 0 ? LimitPolicy.UsagePercent(used, monthly) : 0,
            daily, today, daily > 0 ? LimitPolicy.GetStatus(today, daily) : LimitStatus.Normal,
            daily > 0 ? LimitPolicy.UsagePercent(today, daily) : 0);
    }

    /// <summary>Встановлює місячний ліміт трафіку (0 — без ліміту); добовий ліміт не змінюється.</summary>
    public async Task SetLimitAsync(int userId, int limitMb, Actor actor, CancellationToken ct = default)
    {
        var current = await db.TrafficLimits.FirstOrDefaultAsync(l => l.UserId == userId, ct);
        await SetLimitsAsync(userId, limitMb, current?.DailyLimitMb ?? 0, actor, ct);
    }

    /// <summary>Встановлює місячний і добовий ліміти трафіку (0 — без ліміту).</summary>
    public async Task SetLimitsAsync(int userId, int monthlyMb, int dailyMb, Actor actor, CancellationToken ct = default)
    {
        if (monthlyMb < 0 || monthlyMb > 10_000_000 || dailyMb < 0 || dailyMb > 10_000_000)
            throw new ValidationException(ErrorCodes.InvalidLimit, "Ліміт має бути від 0 до 10 000 000 МБ.");
        if (monthlyMb > 0 && dailyMb > monthlyMb)
            throw new ValidationException(ErrorCodes.InvalidLimit, "Добовий ліміт не може перевищувати місячний.");
        var limit = await db.TrafficLimits.FirstOrDefaultAsync(l => l.UserId == userId, ct);
        if (limit is null)
        {
            limit = new TrafficLimit { UserId = userId };
            db.TrafficLimits.Add(limit);
        }
        var (oldMonthly, oldDaily) = (limit.MonthlyLimitMb, limit.DailyLimitMb);
        limit.MonthlyLimitMb = monthlyMb;
        limit.DailyLimitMb = dailyMb;
        if (monthlyMb > oldMonthly) { limit.WarningSentFor = null; limit.ExceededSentFor = null; }
        if (dailyMb > oldDaily) { limit.DailyWarningSentFor = null; limit.DailyExceededSentFor = null; }
        var details = oldDaily == dailyMb
            ? $"{oldMonthly} → {monthlyMb} МБ"
            : $"місяць {oldMonthly} → {monthlyMb} МБ; доба {oldDaily} → {dailyMb} МБ";
        audit.Record(actor, AuditActions.LimitChanged, nameof(TrafficLimit), userId, details);
        await db.SaveChangesAsync(ct);
    }

    // ---------- Тарифікація споживання (US18, рис. 3.3.2) ----------

    /// <summary>
    /// Онлайн-запит мережевого елемента: дозволити чи заборонити споживання. Спершу перевіряється
    /// ліміт, потім ресурси списуються за правилами пріоритетів: пакети з найближчим строком дії,
    /// далі основний баланс за ціною тарифу.
    /// </summary>
    public async Task<UsageResponse> RateUsageAsync(UsageRequest request, CancellationToken ct = default)
    {
        if (request.Amount <= 0 || request.Amount > 1_000_000)
            throw new ValidationException(ErrorCodes.InvalidAmount, "Обсяг має бути від 1 до 1 000 000.");
        var phone = PhoneNumber.Normalize(request.Phone);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone && u.Role == UserRole.Subscriber, ct)
                   ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var now = clock.Now();
        var month = ClockExtensions.MonthKey(now);
        if (user.IsBlocked)
            return Deny(user, ErrorCodes.AccountBlocked, "Обліковий запис заблоковано.", null);

        var day = ClockExtensions.DayKey(now);
        TrafficLimit? limit = null;
        LimitStatus? limitStatus = null;
        int usedBefore = 0, usedTodayBefore = 0;
        if (request.Kind == UsageKind.Data)
        {
            limit = await db.TrafficLimits.FirstOrDefaultAsync(l => l.UserId == user.Id && (l.MonthlyLimitMb > 0 || l.DailyLimitMb > 0), ct);
            if (limit is not null)
            {
                usedBefore = await UsedDataThisMonthAsync(user.Id, ct);
                usedTodayBefore = await UsedDataTodayAsync(user.Id, ct);
                // Добовий ліміт перевіряється першим: він вужчий і скидається щодоби.
                if (limit.DailyLimitMb > 0 && LimitPolicy.WouldExceed(usedTodayBefore, request.Amount, limit.DailyLimitMb))
                {
                    if (limit.DailyExceededSentFor != day)
                    {
                        limit.DailyExceededSentFor = day;
                        audit.Record(Actor.System("rating"), AuditActions.LimitExceeded, nameof(TrafficLimit), user.Id,
                            $"доба {day}: {usedTodayBefore}+{request.Amount} > {limit.DailyLimitMb} МБ");
                        await notifications.NotifyAsync(user, NotificationTypes.DailyLimitExceeded,
                            new Dictionary<string, object?> { ["limit"] = limit.DailyLimitMb }, ct);
                        await db.SaveChangesAsync(ct);
                    }
                    return Deny(user, ErrorCodes.LimitExceeded, "Добовий ліміт трафіку вичерпано.", LimitStatus.Exceeded);
                }
                if (limit.MonthlyLimitMb > 0 && LimitPolicy.WouldExceed(usedBefore, request.Amount, limit.MonthlyLimitMb))
                {
                    if (limit.ExceededSentFor != month)
                    {
                        limit.ExceededSentFor = month;
                        audit.Record(Actor.System("rating"), AuditActions.LimitExceeded, nameof(TrafficLimit), user.Id,
                            $"{usedBefore}+{request.Amount} > {limit.MonthlyLimitMb} МБ");
                        await notifications.NotifyAsync(user, NotificationTypes.LimitExceeded,
                            new Dictionary<string, object?> { ["limit"] = limit.MonthlyLimitMb }, ct);
                        await db.SaveChangesAsync(ct);
                    }
                    return Deny(user, ErrorCodes.LimitExceeded, "Місячний ліміт трафіку вичерпано.", LimitStatus.Exceeded);
                }
            }
        }

        var active = await db.Subscriptions.Include(s => s.Tariff)
            .FirstOrDefaultAsync(s => s.UserId == user.Id && s.Status == SubscriptionStatus.Active, ct);
        var tariff = active?.Tariff;
        var unitPrice = request.Kind switch
        {
            UsageKind.Data => tariff?.ExtraMbPrice ?? 0,
            UsageKind.Voice => tariff?.ExtraMinutePrice ?? 0,
            UsageKind.Sms => tariff?.ExtraSmsPrice ?? 0,
            UsageKind.RoamingData => tariff?.RoamingMbPrice ?? 0,
            _ => 0,
        };
        PackageKind? packageKind = request.Kind switch
        {
            UsageKind.Data => PackageKind.Data,
            UsageKind.Voice => PackageKind.Voice,
            UsageKind.Sms => PackageKind.Sms,
            _ => null,
        };
        var packages = packageKind is null
            ? []
            : await db.Packages.Where(p => p.UserId == user.Id && p.Kind == packageKind && p.Remaining > 0 && p.ExpiresAt > now)
                .OrderBy(p => p.ExpiresAt).ToListAsync(ct);
        var order = await rules.GetOrderAsync(ct);
        var rating = TrafficRating.Rate(request.Amount,
            packages.Select(p => new PackageSlice(p.Id, p.Remaining, p.ExpiresAt, p.IsBonusResource)),
            unitPrice, user.AvailableFunds, order, now);

        if (!rating.Allowed)
        {
            var message = rating.DenyReason == ErrorCodes.InsufficientFunds
                ? "Недостатньо коштів на балансі."
                : tariff is null ? "Немає активного тарифу, пакети вичерпано." : "Пакети вичерпано, тариф не дозволяє позапакетне споживання.";
            if (rating.DenyReason == ErrorCodes.InsufficientFunds)
            {
                await notifications.NotifyAsync(user, NotificationTypes.ChargeFailed,
                    new Dictionary<string, object?> { ["amount"] = Money.Round(request.Amount * unitPrice), ["service"] = KindName(request.Kind) }, ct);
                await db.SaveChangesAsync(ct);
            }
            return Deny(user, rating.DenyReason ?? ErrorCodes.PackagesExhausted, message, null);
        }

        foreach (var d in rating.Deductions)
            packages.First(p => p.Id == d.PackageId).Remaining -= d.Amount;
        if (rating.MoneyCharged > 0)
        {
            user.Balance -= rating.MoneyCharged;
            db.Transactions.Add(new FinancialTransaction
            {
                UserId = user.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = rating.MoneyCharged,
                MoneyAmount = rating.MoneyCharged, BalanceAfter = user.Balance, Status = TransactionStatus.Completed,
                TariffId = tariff?.Id, TariffVersion = active?.TariffVersion,
                Description = $"{KindName(request.Kind)} поза пакетом: {rating.UnitsFromMoney} {Unit(request.Kind)}", CreatedAt = now,
            });
        }
        var detail = string.Join(", ", rating.Deductions.Select(d => $"{packages.First(p => p.Id == d.PackageId).Name}: {d.Amount}"));
        db.Usage.Add(new UsageRecord
        {
            UserId = user.Id, Kind = request.Kind, Amount = request.Amount, FromPackages = rating.UnitsFromPackages,
            MoneyCharged = rating.MoneyCharged, Source = request.Source, OccurredAt = now,
            Details = string.IsNullOrEmpty(request.Details) ? detail : $"{request.Details}; {detail}".Trim(' ', ';'),
        });

        if (limit is not null)
        {
            LimitStatus? monthlyStatus = null, dailyStatus = null;
            if (limit.MonthlyLimitMb > 0)
            {
                monthlyStatus = LimitPolicy.GetStatus(usedBefore + request.Amount, limit.MonthlyLimitMb);
                if (monthlyStatus == LimitStatus.Warning && limit.WarningSentFor != month)
                {
                    limit.WarningSentFor = month;
                    await notifications.NotifyAsync(user, NotificationTypes.LimitWarning, new Dictionary<string, object?>
                    {
                        ["percent"] = LimitPolicy.UsagePercent(usedBefore + request.Amount, limit.MonthlyLimitMb),
                        ["used"] = usedBefore + request.Amount, ["limit"] = limit.MonthlyLimitMb,
                    }, ct);
                }
            }
            if (limit.DailyLimitMb > 0)
            {
                dailyStatus = LimitPolicy.GetStatus(usedTodayBefore + request.Amount, limit.DailyLimitMb);
                if (dailyStatus == LimitStatus.Warning && limit.DailyWarningSentFor != day)
                {
                    limit.DailyWarningSentFor = day;
                    await notifications.NotifyAsync(user, NotificationTypes.DailyLimitWarning, new Dictionary<string, object?>
                    {
                        ["percent"] = LimitPolicy.UsagePercent(usedTodayBefore + request.Amount, limit.DailyLimitMb),
                        ["used"] = usedTodayBefore + request.Amount, ["limit"] = limit.DailyLimitMb,
                    }, ct);
                }
            }
            // У відповіді — найгірший зі станів двох лімітів.
            limitStatus = (LimitStatus)Math.Max((int)(monthlyStatus ?? LimitStatus.Normal), (int)(dailyStatus ?? LimitStatus.Normal));
        }
        await db.SaveChangesAsync(ct);
        return new UsageResponse(true, "OK", "Дозволено", rating.Deductions, rating.UnitsFromPackages, rating.MoneyCharged,
            user.Balance, limitStatus);
    }

    private static UsageResponse Deny(User user, string code, string message, LimitStatus? status) =>
        new(false, code, message, [], 0, 0, user.Balance, status);

    /// <summary>Імпорт фактичного використання з CSV (FR 2.2.1): phone;kind;amount[;details]. Категорію не змінює (FR 2.2.3).</summary>
    public async Task<ImportResult> ImportUsageCsvAsync(string csv, Actor actor, CancellationToken ct = default)
    {
        var errors = new List<string>();
        int total = 0, applied = 0, denied = 0;
        var lines = (csv ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (raw, index) in lines.Select((l, i) => (l.Trim(), i + 1)))
        {
            if (raw.Length == 0 || raw.StartsWith('#') || raw.StartsWith("phone", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            var parts = raw.Split([';', ','], StringSplitOptions.TrimEntries);
            if (parts.Length < 3 || !Enum.TryParse<UsageKind>(parts[1], true, out var kind) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount))
            {
                errors.Add($"Рядок {index}: очікується phone;Data|Voice|Sms|RoamingData;amount");
                continue;
            }
            try
            {
                var r = await RateUsageAsync(new UsageRequest(parts[0], kind, amount, UsageSource.Import, parts.Length > 3 ? parts[3] : "CSV"), ct);
                if (r.Allowed) applied++;
                else denied++;
            }
            catch (BillingException e)
            {
                errors.Add($"Рядок {index}: {e.Message}");
            }
        }
        if (total == 0) throw new ValidationException(ErrorCodes.InvalidImport, "Файл не містить жодного рядка даних.");
        audit.Record(actor, AuditActions.UsageImported, nameof(UsageRecord), null, $"рядків {total}, застосовано {applied}, відхилено {denied}");
        await db.SaveChangesAsync(ct);
        return new ImportResult(total, applied, denied, errors);
    }

    // ---------- Докупка пакетів (рис. 3.3.1) ----------

    public Task<List<AddonOffer>> AddonOffersAsync(CancellationToken ct = default) =>
        db.AddonOffers.Where(o => o.IsActive).OrderBy(o => o.Price).ToListAsync(ct);

    /// <summary>Купівля додаткового пакета: Split Billing (бонуси → гроші) або відмова без змін.</summary>
    public async Task<(ServicePackage Package, FinancialTransaction Transaction)> PurchaseAddonAsync(int userId, int offerId, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var offer = await db.AddonOffers.FirstOrDefaultAsync(o => o.Id == offerId && o.IsActive, ct)
                    ?? throw new NotFoundException(ErrorCodes.OfferNotFound, "Пакет не знайдено.");
        FinancialTransaction tx;
        try
        {
            tx = await ledger.ChargeAsync(user, offer.Price, $"Додатковий пакет «{offer.Name}»", null, null, null, ct);
        }
        catch (BillingException e) when (e.Code == ErrorCodes.InsufficientFunds)
        {
            await notifications.NotifyAsync(user, NotificationTypes.ChargeFailed,
                new Dictionary<string, object?> { ["amount"] = offer.Price, ["service"] = offer.Name }, ct);
            await db.SaveChangesAsync(ct);
            throw;
        }
        var now = clock.Now();
        var package = new ServicePackage
        {
            UserId = userId, Name = offer.Name, Kind = offer.Kind, Source = PackageSource.Addon,
            Total = offer.Amount, Remaining = offer.Amount, CreatedAt = now, ExpiresAt = now.AddDays(offer.ValidDays),
        };
        db.Packages.Add(package);
        await db.SaveChangesAsync(ct);
        return (package, tx);
    }

    public static string KindName(UsageKind k) => k switch
    {
        UsageKind.Data => "Інтернет",
        UsageKind.Voice => "Дзвінки",
        UsageKind.Sms => "SMS",
        UsageKind.RoamingData => "Роумінг",
        _ => k.ToString(),
    };

    public static string Unit(UsageKind k) => k switch
    {
        UsageKind.Data or UsageKind.RoamingData => "МБ",
        UsageKind.Voice => "хв",
        _ => "шт",
    };
}
