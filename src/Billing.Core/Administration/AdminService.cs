using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Administration;

public sealed record DayValue(DateOnly Day, decimal Value);

public sealed record NamedValue(string Name, decimal Value, int Count);

public sealed record AdminDashboard(
    DateTime From, DateTime To,
    int TotalSubscribers, int ActiveSubscribers, int NewSubscribers,
    int InvoicesToday, int PaymentsSucceeded, int PaymentsFailed,
    decimal Revenue, decimal Refunds, decimal Arpu,
    int OpenTickets, int EscalatedTickets, int UnacknowledgedAlerts,
    IReadOnlyList<DayValue> RevenueByDay,
    IReadOnlyList<NamedValue> ByTariff,
    IReadOnlyList<NamedValue> ByChannel);

public enum ReportType { Revenue, Tariffs, Channels, Transactions, Regions }

public sealed record AuditFilter(DateTime? From, DateTime? To, string? Actor, string? Action, int Page = 1, int PageSize = 50);

/// <summary>Адміністрування, аналітика, аудит і звіти (FR 1.3.1–1.3.4). Усі показники агрегуються з БД.</summary>
public sealed class AdminService(IBillingDb db, IAuditLog audit, TimeProvider clock)
{
    /// <summary>Типи транзакцій, що формують дохід (промокоди — маркетингові витрати, не дохід).</summary>
    private static bool IsRevenue(FinancialTransaction t) =>
        t.Type is TransactionType.TopUp or TransactionType.ExternalPayment && t.Channel != PaymentChannel.Promo;

    public async Task<AdminDashboard> DashboardAsync(DateTime from, DateTime to, CancellationToken ct = default)
    {
        var now = clock.Now();
        var today = now.Date;
        var subscribers = await db.Users.Where(u => u.Role == UserRole.Subscriber).Select(u => new { u.Id, u.CreatedAt }).ToListAsync(ct);
        var activeSubs = await db.Subscriptions.Include(s => s.Tariff).Where(s => s.Status == SubscriptionStatus.Active).ToListAsync(ct);
        var tx = await db.Transactions.Where(t => t.CreatedAt >= from && t.CreatedAt < to).ToListAsync(ct);
        var attempts = await db.PaymentAttempts.Where(a => a.CreatedAt >= from && a.CreatedAt < to).ToListAsync(ct);
        var revenueTx = tx.Where(IsRevenue).ToList();
        var refunds = tx.Where(t => t.Type == TransactionType.Refund).Sum(t => t.Amount);
        var revenue = revenueTx.Sum(t => t.Amount) - refunds;
        var activeCount = activeSubs.Select(s => s.UserId).Distinct().Count();

        var days = Enumerable.Range(0, Math.Max(1, (int)Math.Ceiling((to - from).TotalDays)))
            .Select(i => DateOnly.FromDateTime(from.AddDays(i))).ToList();
        var byDay = days.Select(d => new DayValue(d,
            revenueTx.Where(t => DateOnly.FromDateTime(t.CreatedAt) == d).Sum(t => t.Amount)
            - tx.Where(t => t.Type == TransactionType.Refund && DateOnly.FromDateTime(t.CreatedAt) == d).Sum(t => t.Amount))).ToList();
        var byTariff = activeSubs.GroupBy(s => s.TariffName)
            .Select(g => new NamedValue(g.Key, g.Sum(s => s.Price), g.Count())).OrderByDescending(x => x.Count).ToList();
        var byChannel = revenueTx.GroupBy(t => t.Channel ?? PaymentChannel.Balance)
            .Select(g => new NamedValue(PaymentService.ChannelName(g.Key), g.Sum(t => t.Amount), g.Count())).OrderByDescending(x => x.Value).ToList();

        return new AdminDashboard(from, to,
            subscribers.Count, activeCount, subscribers.Count(s => s.CreatedAt >= from && s.CreatedAt < to),
            await db.Invoices.CountAsync(i => i.CreatedAt >= today, ct),
            attempts.Count(a => a.Status == AttemptStatus.Succeeded), attempts.Count(a => a.Status == AttemptStatus.Failed),
            revenue, refunds, activeCount == 0 ? 0 : Money.Round(revenue / activeCount),
            await db.Tickets.CountAsync(t => t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Rejected, ct),
            await db.Tickets.CountAsync(t => t.Status == TicketStatus.Escalated, ct),
            await db.MonitoringEvents.CountAsync(e => e.AcknowledgedAt == null && e.Severity != Severity.Info, ct),
            byDay, byTariff, byChannel);
    }

    public async Task<(List<AuditEntry> Items, int Total)> AuditAsync(AuditFilter f, CancellationToken ct = default)
    {
        var q = db.Audit.AsQueryable();
        if (f.From is not null) q = q.Where(a => a.At >= f.From);
        if (f.To is not null) q = q.Where(a => a.At < f.To);
        if (!string.IsNullOrWhiteSpace(f.Action)) q = q.Where(a => a.Action.StartsWith(f.Action));
        var items = await q.OrderByDescending(a => a.At).ThenByDescending(a => a.Id).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(f.Actor))
            items = items.Where(a => a.ActorName.Contains(f.Actor, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var page = Math.Max(1, f.Page);
        return (items.Skip((page - 1) * f.PageSize).Take(f.PageSize).ToList(), items.Count);
    }

    public Task<List<string>> AuditActionsAsync(CancellationToken ct = default) =>
        db.Audit.Select(a => a.Action).Distinct().OrderBy(a => a).ToListAsync(ct);

    public async Task<ReportTable> BuildReportAsync(ReportType type, DateTime from, DateTime to, CancellationToken ct = default)
    {
        if (to <= from) throw new ValidationException("INVALID_PERIOD", "Кінець періоду має бути пізніше за початок.");
        if ((to - from).TotalDays > 366) throw new ValidationException("INVALID_PERIOD", "Період звіту — не більше року.");
        var tx = await db.Transactions.Where(t => t.CreatedAt >= from && t.CreatedAt < to).ToListAsync(ct);
        var period = $"{from:yyyy-MM-dd}…{to.AddDays(-1):yyyy-MM-dd}";
        switch (type)
        {
            case ReportType.Revenue:
            {
                var rows = tx.GroupBy(t => DateOnly.FromDateTime(t.CreatedAt)).OrderBy(g => g.Key).Select(g => (IReadOnlyList<object?>)
                [
                    g.Key, g.Where(t => t.Type == TransactionType.TopUp && t.Channel != PaymentChannel.Promo).Sum(t => t.Amount),
                    g.Where(t => t.Type == TransactionType.ExternalPayment).Sum(t => t.Amount),
                    g.Where(t => t.Type == TransactionType.Refund).Sum(t => t.Amount),
                    g.Where(t => t.Type == TransactionType.Charge).Sum(t => t.BonusAmount),
                    g.Where(IsRevenue).Sum(t => t.Amount) - g.Where(t => t.Type == TransactionType.Refund).Sum(t => t.Amount),
                ]).ToList();
                return new ReportTable($"Доходи {period}", ["Дата", "Поповнення, грн", "Прямі оплати, грн", "Повернення, грн", "Оплачено бонусами", "Чистий дохід, грн"], rows);
            }
            case ReportType.Tariffs:
            {
                var subs = await db.Subscriptions.Where(s => s.Status != SubscriptionStatus.PendingPayment).ToListAsync(ct);
                var tariffs = await db.Tariffs.ToListAsync(ct);
                var rows = tariffs.OrderByDescending(t => t.IsActive).ThenBy(t => t.Name).Select(t =>
                {
                    var paid = tx.Where(x => x.TariffId == t.Id && x.Type is TransactionType.Charge or TransactionType.ExternalPayment && x.Description.Contains(t.Name)).ToList();
                    return (IReadOnlyList<object?>)
                    [
                        t.Name, t.Version, t.IsActive ? "активний" : "деактивований", t.MonthlyPrice,
                        subs.Count(s => s.TariffId == t.Id && s.Status == SubscriptionStatus.Active),
                        subs.Count(s => s.TariffId == t.Id && s.StartAt >= from && s.StartAt < to),
                        paid.Sum(x => x.Amount),
                    ];
                }).ToList();
                return new ReportTable($"Тарифи {period}", ["Тариф", "Версія", "Статус", "Абонплата, грн", "Активних підписок", "Підключень за період", "Оплачено за період, грн"], rows);
            }
            case ReportType.Channels:
            {
                var rows = tx.Where(t => t.Type is TransactionType.TopUp or TransactionType.ExternalPayment)
                    .GroupBy(t => t.Channel ?? PaymentChannel.Balance).OrderByDescending(g => g.Sum(t => t.Amount))
                    .Select(g => (IReadOnlyList<object?>)
                    [
                        PaymentService.ChannelName(g.Key), g.Count(), g.Sum(t => t.Amount),
                        g.Count(t => t.Status == TransactionStatus.Refunded), Money.Round(g.Average(t => t.Amount)),
                    ]).ToList();
                return new ReportTable($"Канали поповнення {period}", ["Канал", "Кількість", "Сума, грн", "Повернено", "Середній чек, грн"], rows);
            }
            case ReportType.Regions:
                return await RegionsReportAsync(tx, period, ct);
            default:
            {
                var phones = await db.Users.ToDictionaryAsync(u => u.Id, u => u.Phone, ct);
                var rows = tx.OrderBy(t => t.CreatedAt).Select(t => (IReadOnlyList<object?>)
                [
                    t.Id, t.CreatedAt, phones.GetValueOrDefault(t.UserId), t.Type.ToString(), t.Channel is null ? null : PaymentService.ChannelName(t.Channel.Value),
                    t.Amount, t.MoneyAmount, t.BonusAmount, t.Status.ToString(), t.TariffVersion, t.Description,
                ]).ToList();
                return new ReportTable($"Транзакції {period}", ["ID", "Час (UTC)", "Абонент", "Тип", "Канал", "Сума", "З балансу", "Бонусами", "Статус", "Версія тарифу", "Опис"], rows);
            }
        }
    }

    /// <summary>
    /// «Доходи за регіонами»: чистий дохід (поповнення та прямі оплати мінус повернення) за регіоном абонента,
    /// кількість абонентів регіону та ARPU = чистий дохід / абонентів. Абоненти без регіону — окремим рядком.
    /// </summary>
    private async Task<ReportTable> RegionsReportAsync(List<FinancialTransaction> tx, string period, CancellationToken ct)
    {
        const string none = "Не вказано";
        var users = await db.Users.Where(u => u.Role == UserRole.Subscriber).Select(u => new { u.Id, u.Region }).ToListAsync(ct);
        var regionOf = users.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Region) ? none : u.Region!);
        var rows = regionOf.Values.Distinct()
            .Select(region =>
            {
                var mine = tx.Where(t => regionOf.GetValueOrDefault(t.UserId) == region).ToList();
                var gross = mine.Where(IsRevenue).Sum(t => t.Amount);
                var refunds = mine.Where(t => t.Type == TransactionType.Refund).Sum(t => t.Amount);
                var count = regionOf.Values.Count(r => r == region);
                var net = gross - refunds;
                var crypto = mine.Where(t => IsRevenue(t) && t.Channel == PaymentChannel.Crypto).Sum(t => t.Amount);
                return (Region: region, Count: count, Gross: gross, Refunds: refunds, Net: net, Arpu: count == 0 ? 0 : Money.Round(net / count), Crypto: crypto);
            })
            .OrderByDescending(r => r.Net).ThenBy(r => r.Region == none).ThenBy(r => r.Region, StringComparer.Ordinal)
            .Select(r => (IReadOnlyList<object?>)[r.Region, r.Count, r.Gross, r.Refunds, r.Net, r.Arpu, r.Crypto])
            .ToList();
        return new ReportTable($"Доходи за регіонами {period}",
            ["Регіон", "Абонентів", "Поповнення та оплати, грн", "Повернення, грн", "Чистий дохід, грн", "ARPU, грн", "З них Криптовалюта, грн"], rows);
    }

    public void RecordExport(Actor actor, ReportType type, string format, DateTime from, DateTime to) =>
        audit.Record(actor, AuditActions.ReportExported, "Report", type, $"{format}, {from:yyyy-MM-dd}…{to:yyyy-MM-dd}");

    public Task<List<MonitoringEvent>> MonitoringAsync(bool unacknowledgedOnly, CancellationToken ct = default)
    {
        var q = db.MonitoringEvents.AsQueryable();
        if (unacknowledgedOnly) q = q.Where(e => e.AcknowledgedAt == null);
        return q.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(200).ToListAsync(ct);
    }

    public Task<List<FinancialTransaction>> FindTransactionsAsync(string? phone, TransactionType? type, CancellationToken ct = default)
    {
        var q = db.Transactions.AsQueryable();
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var digits = new string(phone.Where(char.IsDigit).ToArray());
            q = q.Where(t => db.Users.Any(u => u.Id == t.UserId && u.Phone.Contains(digits)));
        }
        if (type is not null) q = q.Where(t => t.Type == type);
        return q.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(100).ToListAsync(ct);
    }

    // ---------- Акції, промокоди, пакети ----------

    public Task<List<BonusPromotion>> PromotionsAsync(CancellationToken ct = default) => db.BonusPromotions.OrderBy(p => p.MinTopUp).ToListAsync(ct);
    public Task<List<BonusExchangeOffer>> ExchangeOffersAsync(CancellationToken ct = default) => db.BonusExchangeOffers.OrderBy(o => o.CostPoints).ToListAsync(ct);
    public Task<List<AddonOffer>> AddonOffersAsync(CancellationToken ct = default) => db.AddonOffers.OrderBy(o => o.Price).ToListAsync(ct);
    public Task<List<PromoCode>> PromoCodesAsync(CancellationToken ct = default) => db.PromoCodes.OrderByDescending(p => p.Id).ToListAsync(ct);

    public async Task<BonusPromotion> CreatePromotionAsync(string name, decimal minTopUp, decimal percent, int validDays, Actor actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || minTopUp < 0 || percent is <= 0 or > 50 || validDays is < 1 or > 365)
            throw new ValidationException(ErrorCodes.InvalidSettings, "Некоректні параметри акції (відсоток 0–50, строк 1–365 днів).");
        var p = new BonusPromotion { Name = name.Trim(), MinTopUp = minTopUp, Percent = percent, ValidDays = validDays, IsActive = true };
        db.BonusPromotions.Add(p);
        audit.Record(actor, AuditActions.PromotionChanged, nameof(BonusPromotion), null, $"створено «{p.Name}»: {percent}% від {minTopUp} грн");
        await db.SaveChangesAsync(ct);
        return p;
    }

    public async Task TogglePromotionAsync(int id, Actor actor, CancellationToken ct = default)
    {
        var p = await db.BonusPromotions.FindAsync([id], ct) ?? throw new NotFoundException(ErrorCodes.OfferNotFound, "Акцію не знайдено.");
        p.IsActive = !p.IsActive;
        audit.Record(actor, AuditActions.PromotionChanged, nameof(BonusPromotion), id, p.IsActive ? "увімкнено" : "вимкнено");
        await db.SaveChangesAsync(ct);
    }

    public async Task<PromoCode> CreatePromoCodeAsync(string code, decimal amount, decimal bonus, int maxUses, int validDays, Actor actor, CancellationToken ct = default)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length is < 4 or > 32 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ValidationException(ErrorCodes.InvalidSettings, "Код: 4–32 латинські літери, цифри або дефіс.");
        if (amount < 0 || bonus < 0 || amount + bonus <= 0 || amount > 1000 || maxUses < 1 || validDays < 1)
            throw new ValidationException(ErrorCodes.InvalidSettings, "Некоректні параметри промокоду.");
        if (await db.PromoCodes.AnyAsync(p => p.Code == code, ct))
            throw new ValidationException(ErrorCodes.InvalidSettings, "Такий промокод уже існує.");
        var p = new PromoCode { Code = code, Amount = amount, BonusAmount = bonus, MaxUses = maxUses, ExpiresAt = clock.Now().AddDays(validDays), IsActive = true };
        db.PromoCodes.Add(p);
        audit.Record(actor, AuditActions.PromotionChanged, nameof(PromoCode), null, $"промокод {code}: {amount} грн + {bonus} бонусів");
        await db.SaveChangesAsync(ct);
        return p;
    }

    public async Task TogglePromoCodeAsync(int id, Actor actor, CancellationToken ct = default)
    {
        var p = await db.PromoCodes.FindAsync([id], ct) ?? throw new NotFoundException(ErrorCodes.OfferNotFound, "Промокод не знайдено.");
        p.IsActive = !p.IsActive;
        audit.Record(actor, AuditActions.PromotionChanged, nameof(PromoCode), id, p.IsActive ? "увімкнено" : "вимкнено");
        await db.SaveChangesAsync(ct);
    }

    public Task<List<User>> SubscribersAsync(CancellationToken ct = default) => SubscribersAsync(null, null, ct);

    /// <summary>Абоненти з фільтром за регіоном і типом розрахунків.</summary>
    public async Task<List<User>> SubscribersAsync(string? region, AccountType? accountType, CancellationToken ct = default)
    {
        var q = db.Users.Where(u => u.Role == UserRole.Subscriber);
        if (!string.IsNullOrWhiteSpace(region)) q = q.Where(u => u.Region == region);
        if (accountType is not null) q = q.Where(u => u.AccountType == accountType);
        return await q.OrderBy(u => u.Phone).ToListAsync(ct);
    }

    /// <summary>Регіон обслуговування (абонент сам у профілі). null — не вказано.</summary>
    public async Task SetRegionAsync(int userId, string? region, Actor actor, CancellationToken ct = default)
    {
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId && x.Role == UserRole.Subscriber, ct)
                ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        region = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
        if (region is not null && !Regions.IsValid(region))
            throw new ValidationException(ErrorCodes.InvalidSettings, "Невідомий регіон.");
        if (u.Region == region) return;
        audit.Record(actor, AuditActions.AccountChanged, nameof(User), userId, $"регіон {u.Region ?? "—"} → {region ?? "—"}");
        u.Region = region;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Тип розрахунків (передплата/контракт), кредитний ліміт і регіон абонента. Зміна фіксується в аудиті.</summary>
    public async Task SetAccountAsync(int userId, AccountType type, decimal creditLimit, string? region, Actor actor, CancellationToken ct = default)
    {
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId && x.Role == UserRole.Subscriber, ct)
                ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        region = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
        if (region is not null && !Regions.IsValid(region))
            throw new ValidationException(ErrorCodes.InvalidSettings, "Невідомий регіон.");
        if (type == AccountType.Prepaid) creditLimit = 0;
        if (creditLimit < 0 || creditLimit > 50_000 || decimal.Round(creditLimit, 2) != creditLimit)
            throw new ValidationException(ErrorCodes.InvalidSettings, "Кредитний ліміт: від 0 до 50 000 грн.");
        if (u.Balance < -creditLimit)
            throw new BillingException(ErrorCodes.InvalidSettings,
                $"Борг {Money.Format(-u.Balance)} перевищує новий кредитний ліміт — спершу поповніть рахунок.");
        var before = $"{u.AccountType}, кредит {u.CreditLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {u.Region ?? "—"}";
        u.AccountType = type;
        u.CreditLimit = creditLimit;
        u.Region = region;
        audit.Record(actor, AuditActions.AccountChanged, nameof(User), userId,
            $"{before} → {type}, кредит {creditLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {region ?? "—"}");
        await db.SaveChangesAsync(ct);
    }

    public async Task SetBlockedAsync(int userId, bool blocked, Actor actor, CancellationToken ct = default)
    {
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId && x.Role == UserRole.Subscriber, ct)
                ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        u.IsBlocked = blocked;
        if (blocked) u.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record(actor, AuditActions.SettingsChanged, nameof(User), userId, blocked ? "заблоковано" : "розблоковано");
        await db.SaveChangesAsync(ct);
    }
}
