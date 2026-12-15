using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Data;

/// <summary>
/// Демонстраційні дані для навчального середовища. Облікові дані тестових користувачів
/// наведено в README (розділ «Тестові облікові записи»).
/// </summary>
public static class DbSeeder
{
    public const string AdminPhone = "+380500000001";
    public const string SupportPhone = "+380500000002";
    public const string DemoPhone = "+380671112233";
    public const string YouthPhone = "+380931234567";
    public const string PostpaidPhone = "+380671230099";
    public const string StaffPassword = "Admin12345";
    public const string SubscriberPassword = "Test12345";

    public static async Task SeedAsync(BillingDbContext db, TimeProvider clock, CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);
        if (await db.Users.AnyAsync(ct)) return;

        var now = clock.Now();
        var subscriberHash = PasswordHasher.Hash(SubscriberPassword);
        var staffHash = PasswordHasher.Hash(StaffPassword);

        // ---------- Довідники ----------
        db.ChargingRules.AddRange(
            new ChargingRule { Source = ChargingSource.Bonus, Priority = 1 },
            new ChargingRule { Source = ChargingSource.Package, Priority = 2 },
            new ChargingRule { Source = ChargingSource.MainBalance, Priority = 3 });
        foreach (var (k, v) in SettingsService.Defaults) db.Settings.Add(new SystemSetting { Key = k, Value = v });

        Tariff T(string name, string desc, decimal price, int gb, int min, int sms, TariffFocus focus,
            SubscriberCategory? cat = null, decimal mb = 0.02m, bool active = true, AccountType? account = null) => new()
        {
            // Позапакетні ціни трохи нижчі за ринкові: ≈20 грн/ГБ, 0.8 грн/хв, 0.5 грн/SMS, роумінг ≈150 грн/ГБ.
            Name = name, Description = desc, MonthlyPrice = price, DataMbIncluded = gb * 1024, MinutesIncluded = min,
            SmsIncluded = sms, ExtraMbPrice = mb, ExtraMinutePrice = 0.8m, ExtraSmsPrice = 0.5m, RoamingMbPrice = 0.15m,
            Focus = focus, TargetCategory = cat, AccountType = account, IsActive = active, Version = 1,
            EffectiveFrom = now.AddDays(-120), CreatedAt = now.AddDays(-120), UpdatedAt = now.AddDays(-120),
        };
        // Ціни трохи нижчі за ринкові пакети українських операторів (грудень 2026), за 30 днів.
        var smart = T("Смарт 100", "Збалансований тариф для щоденного користування.", 320m, 25, 600, 100, TariffFocus.Balanced);
        var unlim = T("Безлім Інтернет", "Багато інтернету для стрімінгу та роботи.", 490m, 60, 1000, 100, TariffFocus.Internet);
        var talk = T("Розмовляй", "Для тих, хто багато дзвонить.", 290m, 15, 1500, 200, TariffFocus.Calls);
        var basic = T("Базовий", "Мінімальний набір послуг за низькою ціною. Інтернет лише в межах пакета.", 160m, 10, 300, 100, TariffFocus.Balanced, mb: 0);
        var youth = T("Молодіжний", "Для абонентів молодіжної категорії (до 25 років).", 220m, 30, 500, 100, TariffFocus.Internet, SubscriberCategory.Youth);
        var senior = T("Сеньйор", "Пільговий тариф для абонентів 60+.", 170m, 15, 1000, 100, TariffFocus.Calls, SubscriberCategory.Senior);
        var archived = T("Архівний 2024", "Тариф більше не підключається.", 199m, 5, 200, 50, TariffFocus.Balanced, active: false);
        var contract = T("Контракт 40", "Контрактний тариф з оплатою за фактом і кредитним лімітом.", 390m, 40, 800, 100, TariffFocus.Balanced,
            account: AccountType.Postpaid);
        db.Tariffs.AddRange(smart, unlim, talk, basic, youth, senior, archived, contract);

        db.BonusPromotions.AddRange(
            new BonusPromotion { Name = "Кешбек 5% від 100 грн", MinTopUp = 100, Percent = 5, ValidDays = 30 },
            new BonusPromotion { Name = "Кешбек 10% від 500 грн", MinTopUp = 500, Percent = 10, ValidDays = 60 });
        db.BonusExchangeOffers.AddRange(
            new BonusExchangeOffer { Name = "1 ГБ за 100 балів", CostPoints = 100, PackageKind = PackageKind.Data, PackageAmount = 1024, ValidDays = 14 },
            new BonusExchangeOffer { Name = "100 хвилин за 50 балів", CostPoints = 50, PackageKind = PackageKind.Voice, PackageAmount = 100, ValidDays = 30 },
            new BonusExchangeOffer { Name = "50 SMS за 20 балів", CostPoints = 20, PackageKind = PackageKind.Sms, PackageAmount = 50, ValidDays = 30 });
        db.AddonOffers.AddRange(
            new AddonOffer { Name = "Додатково 5 ГБ", Kind = PackageKind.Data, Amount = 5 * 1024, Price = 80, ValidDays = 30 },
            new AddonOffer { Name = "Додатково 1 ГБ на добу", Kind = PackageKind.Data, Amount = 1024, Price = 20, ValidDays = 1 },
            new AddonOffer { Name = "Додатково 200 хвилин", Kind = PackageKind.Voice, Amount = 200, Price = 60, ValidDays = 30 });
        db.PromoCodes.AddRange(
            new PromoCode { Code = "WELCOME50", Amount = 50, BonusAmount = 20, MaxUses = 1000, ExpiresAt = now.AddDays(90) },
            new PromoCode { Code = "BONUS100", Amount = 0, BonusAmount = 100, MaxUses = 100, ExpiresAt = now.AddDays(30) });

        // ---------- Користувачі ----------
        User U(string phone, string name, UserRole role, decimal balance, DateOnly? birth, SubscriberCategory cat, int daysAgo, string? email = null) => new()
        {
            Phone = phone, Name = name, Role = role, Balance = balance, BirthDate = birth, Category = cat, Email = email,
            PasswordHash = role == UserRole.Subscriber ? subscriberHash : staffHash, CreatedAt = now.AddDays(-daysAgo), Language = "uk",
        };
        var admin = U(AdminPhone, "Адміністратор білінгу", UserRole.Admin, 0, null, SubscriberCategory.Standard, 200, "admin@billing.test");
        var support = U(SupportPhone, "Оператор підтримки", UserRole.Support, 0, null, SubscriberCategory.Standard, 200);
        var olena = U(DemoPhone, "Олена Коваль", UserRole.Subscriber, 450, new DateOnly(1994, 3, 12), SubscriberCategory.Standard, 95, "olena@example.test");
        var taras = U(YouthPhone, "Тарас Мельник", UserRole.Subscriber, 40, new DateOnly(2004, 9, 1), SubscriberCategory.Youth, 20);
        var others = new[]
        {
            U("+380501234500", "Ірина Бондар", UserRole.Subscriber, 320, new DateOnly(1988, 1, 5), SubscriberCategory.Standard, 80),
            U("+380662223344", "Петро Савчук", UserRole.Subscriber, 15, new DateOnly(1957, 6, 20), SubscriberCategory.Senior, 60),
            U("+380731112200", "Марія Лисенко", UserRole.Subscriber, 210, new DateOnly(1999, 11, 2), SubscriberCategory.Standard, 45),
            U("+380981230000", "Андрій Шевчук", UserRole.Subscriber, 5, new DateOnly(1979, 4, 17), SubscriberCategory.Standard, 30),
            U("+380953334455", "Софія Ткач", UserRole.Subscriber, 90, new DateOnly(2006, 2, 28), SubscriberCategory.Youth, 12),
            U(PostpaidPhone, "Василь Гнатюк", UserRole.Subscriber, -120, new DateOnly(1983, 7, 9), SubscriberCategory.Standard, 70, "vasyl@example.test"),
        };
        // Контрактний абонент: баланс може бути від'ємним у межах кредитного ліміту.
        others[5].AccountType = AccountType.Postpaid;
        others[5].CreditLimit = 300;
        // Регіони для звіту «Доходи за регіонами».
        olena.Region = "м. Київ";
        taras.Region = "Львівська";
        string[] regionsOfOthers = ["Київська", "Полтавська", "Одеська", "Харківська", "Львівська", "Дніпропетровська"];
        for (var i = 0; i < others.Length; i++) others[i].Region = regionsOfOthers[i];
        db.Users.AddRange([admin, support, olena, taras, .. others]);
        await db.SaveChangesAsync(ct);

        // ---------- Підписки та пакети ----------
        Subscription Sub(User u, Tariff t, SubscriptionStatus st, DateTime start, DateTime end) => new()
        {
            UserId = u.Id, TariffId = t.Id, TariffVersion = 1, TariffName = t.Name, Price = t.MonthlyPrice, Status = st,
            AutoRenew = true, CreatedAt = start, StartAt = start, EndAt = end,
        };
        var olenaOld = Sub(olena, talk, SubscriptionStatus.Archived, now.AddDays(-320), now.AddDays(-50));
        var olenaPrev = Sub(olena, archived, SubscriptionStatus.Archived, now.AddDays(-50), now.AddDays(-20));
        var olenaNow = Sub(olena, smart, SubscriptionStatus.Active, now.AddDays(-20), now.AddDays(10));
        db.Subscriptions.AddRange(olenaOld, olenaPrev, olenaNow);
        var activeOthers = new[]
        {
            Sub(others[0], unlim, SubscriptionStatus.Active, now.AddDays(-5), now.AddDays(25)),
            Sub(others[1], senior, SubscriptionStatus.Active, now.AddDays(-12), now.AddDays(18)),
            Sub(others[2], smart, SubscriptionStatus.Active, now.AddDays(-28), now.AddDays(2)),
            Sub(others[4], youth, SubscriptionStatus.Active, now.AddDays(-3), now.AddDays(27)),
            Sub(others[5], contract, SubscriptionStatus.Active, now.AddDays(-9), now.AddDays(21)),
        };
        db.Subscriptions.AddRange(activeOthers);
        await db.SaveChangesAsync(ct);

        ServicePackage P(User u, string name, PackageKind k, PackageSource src, int total, int rem, DateTime exp, int? subId = null) => new()
        {
            UserId = u.Id, Name = name, Kind = k, Source = src, Total = total, Remaining = rem, CreatedAt = now.AddDays(-20),
            ExpiresAt = exp, SubscriptionId = subId,
        };
        db.Packages.AddRange(
            P(olena, "Смарт 100: інтернет", PackageKind.Data, PackageSource.Tariff, 25 * 1024, 16200, olenaNow.EndAt!.Value, olenaNow.Id),
            P(olena, "Смарт 100: хвилини", PackageKind.Voice, PackageSource.Tariff, 600, 384, olenaNow.EndAt!.Value, olenaNow.Id),
            P(olena, "Смарт 100: SMS", PackageKind.Sms, PackageSource.Tariff, 100, 0, olenaNow.EndAt!.Value, olenaNow.Id),
            P(olena, "Бонусний 1 ГБ (акція)", PackageKind.Data, PackageSource.Bonus, 1024, 1024, now.AddDays(3)));
        foreach (var s in activeOthers)
        {
            var t = new[] { unlim, senior, smart, youth, contract }.First(x => x.Id == s.TariffId);
            var owner = others.First(o => o.Id == s.UserId);
            db.Packages.Add(P(owner, $"{t.Name}: інтернет", PackageKind.Data, PackageSource.Tariff, t.DataMbIncluded, t.DataMbIncluded / 2, s.EndAt!.Value, s.Id));
            db.Packages.Add(P(owner, $"{t.Name}: хвилини", PackageKind.Voice, PackageSource.Tariff, t.MinutesIncluded, t.MinutesIncluded / 2, s.EndAt!.Value, s.Id));
        }
        db.TrafficLimits.Add(new TrafficLimit { UserId = olena.Id, MonthlyLimitMb = 20480, DailyLimitMb = 2048 });

        // ---------- Фінансова історія для дашборду й звітів (останні 30 днів) ----------
        var rnd = new Random(42);
        var payers = new[] { olena, others[0], others[2], others[3], others[4], taras };
        var channels = new[] { PaymentChannel.Card, PaymentChannel.Card, PaymentChannel.GooglePay, PaymentChannel.ApplePay, PaymentChannel.Terminal };
        var seq = 1000;
        for (var d = 29; d >= 1; d--)
        {
            for (var k = 0; k < rnd.Next(1, 4); k++)
            {
                var u = payers[rnd.Next(payers.Length)];
                var amount = new[] { 50m, 100m, 150m, 200m, 300m, 500m }[rnd.Next(6)];
                var ch = channels[rnd.Next(channels.Length)];
                var at = now.AddDays(-d).AddHours(rnd.Next(8, 20));
                var inv = new Invoice
                {
                    Number = $"INV-SEED-{seq}", UserId = u.Id, Purpose = InvoicePurpose.TopUp, Amount = amount, Status = InvoiceStatus.Paid,
                    IdemKey = $"seed-{seq}", PublicToken = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                    Channel = ch, CreatedAt = at, PaidAt = at, Description = "Поповнення рахунку",
                };
                db.Invoices.Add(inv);
                await db.SaveChangesAsync(ct);
                var failed = rnd.Next(5) == 0;
                if (failed)
                    db.PaymentAttempts.Add(new PaymentAttempt { InvoiceId = inv.Id, Channel = ch, Status = AttemptStatus.Failed, Error = "Відмова банку", CreatedAt = at.AddMinutes(-3), CompletedAt = at.AddMinutes(-3) });
                db.PaymentAttempts.Add(new PaymentAttempt { InvoiceId = inv.Id, Channel = ch, Status = AttemptStatus.Succeeded, ProviderTxId = $"SEED-{seq}", CreatedAt = at, CompletedAt = at });
                db.Transactions.Add(new FinancialTransaction
                {
                    UserId = u.Id, Type = TransactionType.TopUp, Channel = ch, Amount = amount, MoneyAmount = amount, BalanceAfter = u.Balance,
                    Status = TransactionStatus.Completed, InvoiceId = inv.Id, ExternalId = $"SEED-{seq}",
                    Description = $"Поповнення · {PaymentService.ChannelName(ch)}", CreatedAt = at,
                });
                seq++;
            }
        }

        // Поповнення Олени з бонусом, який ще не витрачено (рефанд дозволено) і з витраченим (рефанд блокується).
        var tx1 = new FinancialTransaction
        {
            UserId = olena.Id, Type = TransactionType.TopUp, Channel = PaymentChannel.Card, Amount = 100, MoneyAmount = 100, BalanceAfter = 450,
            Status = TransactionStatus.Completed, ExternalId = "SEED-OLENA-1", Description = "Поповнення · Банківська картка", CreatedAt = now.AddDays(-2),
        };
        var tx2 = new FinancialTransaction
        {
            UserId = olena.Id, Type = TransactionType.TopUp, Channel = PaymentChannel.Card, Amount = 500, MoneyAmount = 500, BalanceAfter = 670,
            Status = TransactionStatus.Completed, ExternalId = "SEED-OLENA-2", Description = "Поповнення · Банківська картка", CreatedAt = now.AddDays(-15),
        };
        db.Transactions.AddRange(tx1, tx2);
        db.Transactions.Add(new FinancialTransaction
        {
            UserId = olena.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = 320, MoneyAmount = 280, BonusAmount = 40,
            BalanceAfter = 170, Status = TransactionStatus.Completed, TariffId = smart.Id, TariffVersion = 1,
            Description = "Підключення тарифу «Смарт 100»", CreatedAt = now.AddDays(-20),
        });
        await db.SaveChangesAsync(ct);
        db.BonusEntries.AddRange(
            new BonusEntry { UserId = olena.Id, Type = BonusType.Cashback, Amount = 5, Remaining = 5, CreatedAt = tx1.CreatedAt, ExpiresAt = now.AddDays(28), SourceTransactionId = tx1.Id, Note = "Кешбек 5% від 100 грн" },
            new BonusEntry { UserId = olena.Id, Type = BonusType.Cashback, Amount = 50, Remaining = 10, CreatedAt = tx2.CreatedAt, ExpiresAt = now.AddDays(45), SourceTransactionId = tx2.Id, Note = "Кешбек 10% від 500 грн" },
            new BonusEntry { UserId = olena.Id, Type = BonusType.Promo, Amount = 120, Remaining = 120, CreatedAt = now.AddDays(-10), ExpiresAt = now.AddDays(5), Note = "Промо-бали «Зимова акція»" },
            new BonusEntry { UserId = olena.Id, Type = BonusType.Promo, Amount = 30, Remaining = 30, CreatedAt = now.AddDays(-40), ExpiresAt = now.AddDays(-1), Note = "Прострочені промо-бали" });
        db.BonusMovements.AddRange(
            new BonusMovement { UserId = olena.Id, Delta = 50, Reason = BonusMovementReason.Accrual, RelatedTransactionId = tx2.Id, Description = "Кешбек 10% · Кешбек 10% від 500 грн", CreatedAt = tx2.CreatedAt },
            new BonusMovement { UserId = olena.Id, Delta = -40, Reason = BonusMovementReason.Spend, Description = "Підключення тарифу «Смарт 100»", CreatedAt = now.AddDays(-20) },
            new BonusMovement { UserId = olena.Id, Delta = 5, Reason = BonusMovementReason.Accrual, RelatedTransactionId = tx1.Id, Description = "Кешбек 5% · Кешбек 5% від 100 грн", CreatedAt = tx1.CreatedAt },
            new BonusMovement { UserId = olena.Id, Delta = 120, Reason = BonusMovementReason.Accrual, Description = "Промо-бали «Зимова акція»", CreatedAt = now.AddDays(-10) });

        // ---------- Історія витрат за попередні місяці (графік «Витрати за місяцями») ----------
        // Лише історичні записи: поточні баланси не змінюються (BalanceAfter — довідкове значення).
        void History(User u, Tariff t, int fromDay, int toDay, string tag)
        {
            var hr = new Random(u.Id * 31);
            var n = 0;
            for (var d = fromDay; d >= toDay; d -= 30, n++)
            {
                var at = now.AddDays(-d).AddHours(10);
                var top = t.MonthlyPrice + 50 * hr.Next(0, 4);
                db.Transactions.Add(new FinancialTransaction
                {
                    UserId = u.Id, Type = TransactionType.TopUp, Channel = PaymentChannel.Card, Amount = top, MoneyAmount = top, BalanceAfter = u.Balance, Status = TransactionStatus.Completed,
                    ExternalId = $"SEED-HIST-{tag}-{n}-T", Description = "Поповнення · Банківська картка", CreatedAt = at.AddHours(-2),
                });
                db.Transactions.Add(new FinancialTransaction
                {
                    UserId = u.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = t.MonthlyPrice, MoneyAmount = t.MonthlyPrice,
                    BalanceAfter = u.Balance, Status = TransactionStatus.Completed, TariffId = t.Id, TariffVersion = 1,
                    Description = $"Автопродовження «{t.Name}»", CreatedAt = at,
                });
                if (hr.Next(3) == 0)
                    db.Transactions.Add(new FinancialTransaction
                    {
                        UserId = u.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = 80, MoneyAmount = 80,
                        BalanceAfter = u.Balance, Status = TransactionStatus.Completed, Description = "Додатковий пакет «Додатково 5 ГБ»", CreatedAt = at.AddDays(12),
                    });
                if (hr.Next(2) == 0)
                {
                    var over = Math.Round(5m + hr.Next(0, 60), 2);
                    db.Transactions.Add(new FinancialTransaction
                    {
                        UserId = u.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = over, MoneyAmount = over,
                        BalanceAfter = u.Balance, Status = TransactionStatus.Completed, TariffId = t.Id, TariffVersion = 1,
                        Description = $"Дзвінки поза пакетом: {(int)(over / 0.8m)} хв", CreatedAt = at.AddDays(20),
                    });
                }
            }
        }
        History(olena, talk, 320, 80, "OLENA");
        db.Transactions.Add(new FinancialTransaction
        {
            UserId = olena.Id, Type = TransactionType.Charge, Channel = PaymentChannel.Balance, Amount = archived.MonthlyPrice, MoneyAmount = archived.MonthlyPrice,
            BalanceAfter = olena.Balance, Status = TransactionStatus.Completed, TariffId = archived.Id, TariffVersion = 1,
            Description = $"Перехід на тариф «{archived.Name}»", CreatedAt = now.AddDays(-50),
        });
        History(others[2], smart, 208, 58, "S2");
        await db.SaveChangesAsync(ct);

        // Споживання за останні дні
        for (var d = 14; d >= 1; d--)
        {
            db.Usage.Add(new UsageRecord { UserId = olena.Id, Kind = UsageKind.Data, Amount = 250 + rnd.Next(300), FromPackages = 250, Source = UsageSource.Network, OccurredAt = now.AddDays(-d), Details = "Смарт 100: інтернет" });
            db.Usage.Add(new UsageRecord { UserId = olena.Id, Kind = UsageKind.Voice, Amount = 5 + rnd.Next(10), FromPackages = 5, Source = UsageSource.Network, OccurredAt = now.AddDays(-d).AddHours(3), Details = "Смарт 100: хвилини" });
        }

        // Сповіщення, тікети, аудит, моніторинг
        db.Notifications.AddRange(
            new Notification { UserId = olena.Id, Channel = NotificationChannel.InApp, Type = NotificationTypes.TopUp, Title = "Рахунок поповнено", Body = "Ваш рахунок поповнено на 100.00 грн. Баланс: 450.00 грн.", CreatedAt = tx1.CreatedAt },
            new Notification { UserId = olena.Id, Channel = NotificationChannel.InApp, Type = NotificationTypes.BonusAccrued, Title = "Нараховано бонуси", Body = "Вам нараховано 5 бонусів за акцією «Кешбек 5% від 100 грн».", CreatedAt = tx1.CreatedAt });
        var ticket = new Ticket
        {
            SubscriberId = olena.Id, CreatedById = olena.Id, Type = TicketType.Billing, Subject = "Списання за SMS понад пакет",
            Description = "Не розумію, чому SMS-пакет закінчився так швидко.", Status = TicketStatus.InProgress, AssigneeId = support.Id,
            CreatedAt = now.AddDays(-3), UpdatedAt = now.AddDays(-2),
        };
        ticket.Comments.Add(new TicketComment { AuthorId = support.Id, AuthorName = support.Name, Text = "Перевіряю історію споживання SMS.", IsInternal = false, CreatedAt = now.AddDays(-2) });
        db.Tickets.Add(ticket);
        db.Tickets.Add(new Ticket
        {
            SubscriberId = others[3].Id, CreatedById = support.Id, Type = TicketType.Technical, Subject = "Немає інтернету після поповнення",
            Description = "Абонент повідомляє, що після поповнення інтернет не працює.", Status = TicketStatus.New, CreatedAt = now.AddHours(-5), UpdatedAt = now.AddHours(-5),
        });
        db.Audit.AddRange(
            new AuditEntry { At = now.AddDays(-30), ActorId = admin.Id, ActorName = admin.Name, Action = AuditActions.TariffDeactivated, EntityType = nameof(Tariff), EntityId = "7", Details = "Архівний 2024" },
            new AuditEntry { At = now.AddDays(-1), ActorName = "seed", Action = "system.seed", EntityType = "Database", Details = "Демонстраційні дані створено" });
        db.MonitoringEvents.Add(new MonitoringEvent { At = now.AddDays(-1), Severity = Severity.Warning, Source = "payments", Message = "Неуспішна оплата INV-SEED-1003: відмова банку" });
        await db.SaveChangesAsync(ct);
    }
}
