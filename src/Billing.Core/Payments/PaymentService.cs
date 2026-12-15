using System.Security.Cryptography;
using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Bonuses;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Payments;

/// <summary>Результат обробки callback-у. Pending — провайдер ще не завершив операцію (3DS, очікування), стан не змінено.</summary>
public enum CallbackOutcome { Applied, Declined, Duplicate, Pending }

public sealed record RefundPreview(
    FinancialTransaction Transaction,
    IReadOnlyList<BonusEntry> LinkedBonuses,
    decimal BonusToCancel,
    bool CanRefund,
    string? BlockCode,
    string? BlockReason);

/// <summary>
/// Оплата, інвойси та повернення коштів (FR 2.4.x, 1.4.x). Кожен сценарій фіксується одним
/// SaveChanges — тариф не активується без підтвердженого платежу (NFR-R-1), повторний callback
/// з тим самим ідентифікатором не зараховується двічі (NFR-R-2, BILL-17).
/// </summary>
public sealed class PaymentService(
    IBillingDb db,
    IPaymentGateway gateway,
    TariffService tariffs,
    LedgerService ledger,
    BonusService bonuses,
    NotificationService notifications,
    MonitoringService monitoring,
    SettingsService settings,
    IAuditLog audit,
    TimeProvider clock)
{
    public static readonly PaymentChannel[] GatewayChannels =
        [PaymentChannel.Card, PaymentChannel.GooglePay, PaymentChannel.ApplePay];
    // Криптовалюта — окремий симульований провайдер (CryptoPaymentService, /gateway/crypto/{id}).

    // ---------- Інвойси ----------

    /// <summary>Створює інвойс поповнення (FR 2.4.1). Той самий ключ повертає той самий інвойс.</summary>
    public async Task<Invoice> CreateTopUpInvoiceAsync(int userId, decimal amount, PaymentChannel channel, string idemKey, CancellationToken ct = default)
    {
        Money.ValidateAmount(amount);
        if (channel is PaymentChannel.Promo or PaymentChannel.Balance)
            throw new ValidationException("INVALID_CHANNEL", "Недоступний канал поповнення.");
        if (string.IsNullOrWhiteSpace(idemKey) || idemKey.Length > 64)
            throw new ValidationException("INVALID_IDEMKEY", "Некоректний ключ ідемпотентності.");

        var existing = await db.Invoices.FirstOrDefaultAsync(i => i.IdemKey == idemKey && i.UserId == userId, ct);
        if (existing is not null) return existing;
        _ = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");

        var invoice = TariffService.NewInvoice(userId, InvoicePurpose.TopUp, amount, idemKey, $"Поповнення рахунку · {ChannelName(channel)}", clock.Now());
        invoice.Channel = channel;
        if (channel == PaymentChannel.Terminal)
            invoice.TerminalCode = await NewTerminalCodeAsync(ct);
        db.Invoices.Add(invoice);
        audit.Record(new Actor(userId, $"user {userId}", UserRole.Subscriber), AuditActions.InvoiceCreated, nameof(Invoice), null,
            $"{invoice.Number}: {amount} грн, {channel}");
        await db.SaveChangesAsync(ct);
        return invoice;
    }

    public async Task<Invoice> GetInvoiceAsync(int invoiceId, int userId, CancellationToken ct = default) =>
        await db.Invoices.Include(i => i.Subscription).FirstOrDefaultAsync(i => i.Id == invoiceId && i.UserId == userId, ct)
        ?? throw new NotFoundException(ErrorCodes.InvoiceNotFound, "Інвойс не знайдено.");

    public Task<Invoice?> GetInvoiceByTokenAsync(string token, CancellationToken ct = default) =>
        token.Length < 32 ? Task.FromResult<Invoice?>(null) : db.Invoices.FirstOrDefaultAsync(i => i.PublicToken == token, ct);

    public Task<List<Invoice>> InvoicesAsync(int userId, CancellationToken ct = default) =>
        db.Invoices.Where(i => i.UserId == userId).OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).Take(50).ToListAsync(ct);

    public Task<List<PaymentAttempt>> AttemptsAsync(int invoiceId, CancellationToken ct = default) =>
        db.PaymentAttempts.Where(a => a.InvoiceId == invoiceId).OrderByDescending(a => a.Id).ToListAsync(ct);

    public async Task<List<FinancialTransaction>> TransactionsAsync(int userId, DateTime? from = null, DateTime? to = null, CancellationToken ct = default)
    {
        var q = db.Transactions.Where(t => t.UserId == userId);
        if (from is not null) q = q.Where(t => t.CreatedAt >= from);
        if (to is not null) q = q.Where(t => t.CreatedAt < to);
        return await q.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(200).ToListAsync(ct);
    }

    /// <summary>
    /// Скасування власного неоплаченого інвойсу абонентом. Незавершені спроби оплати (шлюз, крипто)
    /// закриваються, зарезервована підписка звільняється; пізні callback-и за скасованим інвойсом
    /// гроші не зараховують (<see cref="HandleGatewayResultAsync"/>).
    /// </summary>
    public async Task CancelInvoiceAsync(int invoiceId, int userId, CancellationToken ct = default)
    {
        var invoice = await GetInvoiceAsync(invoiceId, userId, ct);
        if (invoice.Status != InvoiceStatus.Pending)
            throw new BillingException(ErrorCodes.InvoiceNotPending, "Інвойс уже оброблено.");
        var now = clock.Now();
        invoice.Status = InvoiceStatus.Cancelled;
        if (invoice.Subscription is { Status: SubscriptionStatus.PendingPayment } sub)
            sub.Status = SubscriptionStatus.Cancelled;

        foreach (var attempt in await db.PaymentAttempts.Where(a => a.InvoiceId == invoice.Id && a.Status == AttemptStatus.Pending).ToListAsync(ct))
        {
            attempt.Status = AttemptStatus.Failed;
            attempt.Error = "Інвойс скасовано абонентом";
            attempt.CompletedAt = now;
        }
        foreach (var c in await db.CryptoInvoices.Where(c => c.InvoiceId == invoice.Id && c.Status == CryptoInvoiceStatus.Pending).ToListAsync(ct))
            c.Status = CryptoInvoiceStatus.Expired;

        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        audit.Record(Actor.Of(user), AuditActions.InvoiceCancelled, nameof(Invoice), invoice.Id, $"{invoice.Number}: {invoice.Amount} грн");
        await notifications.NotifyAsync(user, NotificationTypes.InvoiceCancelled,
            new Dictionary<string, object?> { ["invoice"] = invoice.Number, ["amount"] = invoice.Amount }, ct);
        await db.SaveChangesAsync(ct);
    }

    // ---------- Оплата через шлюз ----------

    /// <summary>
    /// Починає оплату інвойсу через зовнішній канал. Повторна спроба після відмови використовує
    /// той самий інвойс та ключ ідемпотентності (FR 2.4.7).
    /// </summary>
    public async Task<CheckoutSession> StartGatewayPaymentAsync(int invoiceId, int userId, PaymentChannel channel, CancellationToken ct = default)
    {
        if (!GatewayChannels.Contains(channel))
            throw new ValidationException("INVALID_CHANNEL", "Канал не підтримує онлайн-оплату.");
        var invoice = await GetInvoiceAsync(invoiceId, userId, ct);
        if (invoice.Status != InvoiceStatus.Pending)
            throw new BillingException(ErrorCodes.InvoiceNotPending, "Інвойс уже сплачено або скасовано.");
        var attempt = new PaymentAttempt { InvoiceId = invoice.Id, Channel = channel, Status = AttemptStatus.Pending, CreatedAt = clock.Now() };
        db.PaymentAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        return await gateway.CreateCheckoutAsync(
            new CheckoutRequest(attempt.Id, invoice.Number, invoice.Amount, channel, invoice.IdemKey, invoice.Description), ct);
    }

    /// <summary>Обробляє підтверджений результат платежу від шлюзу (callback).</summary>
    public async Task<CallbackOutcome> HandleGatewayResultAsync(GatewayResult result, CancellationToken ct = default)
    {
        var attempt = await db.PaymentAttempts.FindAsync([result.AttemptId], ct)
                      ?? throw new NotFoundException("ATTEMPT_NOT_FOUND", "Спробу оплати не знайдено.");
        var invoice = await db.Invoices.Include(i => i.Subscription).ThenInclude(s => s!.Tariff)
            .FirstAsync(i => i.Id == attempt.InvoiceId, ct);
        var user = await db.Users.FirstAsync(u => u.Id == invoice.UserId, ct);

        // Пізній callback за скасованим інвойсом: гроші не зараховуються, подія фіксується в аудиті.
        if (invoice.Status == InvoiceStatus.Cancelled)
        {
            if (attempt.Status == AttemptStatus.Pending)
            {
                attempt.Status = AttemptStatus.Failed;
                attempt.Error = "Інвойс скасовано абонентом";
                attempt.CompletedAt = clock.Now();
            }
            audit.Record(Actor.System("gateway"), AuditActions.PaymentAfterCancel, nameof(Invoice), invoice.Id,
                $"{invoice.Number}: success={result.Success}, tx {result.ProviderTxId}");
            await db.SaveChangesAsync(ct);
            if (result.Success)
                await monitoring.RaiseAsync(Severity.Warning, "payments",
                    $"Оплата за скасованим інвойсом {invoice.Number}",
                    $"Провайдер підтвердив tx {result.ProviderTxId}, але інвойс скасовано — кошти треба повернути через провайдера.", ct);
            return CallbackOutcome.Declined;
        }

        // Ідемпотентність: повторне підтвердження тієї самої операції нічого не змінює.
        var alreadyApplied = result.ProviderTxId is not null &&
                             await db.Transactions.AnyAsync(t => t.ExternalId == result.ProviderTxId, ct);
        if (alreadyApplied || attempt.Status != AttemptStatus.Pending)
        {
            audit.Record(Actor.System("gateway"), AuditActions.PaymentDuplicate, nameof(PaymentAttempt), attempt.Id,
                $"{invoice.Number}, tx {result.ProviderTxId}");
            await db.SaveChangesAsync(ct);
            return CallbackOutcome.Duplicate;
        }

        var now = clock.Now();
        attempt.CompletedAt = now;
        attempt.ProviderTxId = result.ProviderTxId;

        if (invoice.Status != InvoiceStatus.Pending && result.Success)
        {
            attempt.Status = AttemptStatus.Failed;
            attempt.Error = "Інвойс уже сплачено іншою спробою";
            monitoring.Track(Severity.Warning, "payments", $"Подвійна оплата інвойсу {invoice.Number}",
                $"Спроба {attempt.Id}, tx {result.ProviderTxId} — потрібне повернення через провайдера.");
            await db.SaveChangesAsync(ct);
            return CallbackOutcome.Duplicate;
        }

        if (!result.Success || result.Amount != invoice.Amount)
        {
            var reason = result.Success ? "сума не збігається з інвойсом" : result.Error ?? "відмова банку";
            attempt.Status = AttemptStatus.Failed;
            attempt.Error = reason;
            audit.Record(Actor.Of(user), AuditActions.PaymentFailed, nameof(Invoice), invoice.Id, $"{invoice.Number}: {reason}");
            await notifications.NotifyAsync(user, NotificationTypes.PaymentFailed,
                new Dictionary<string, object?> { ["invoice"] = invoice.Number, ["amount"] = invoice.Amount, ["reason"] = reason }, ct);
            await db.SaveChangesAsync(ct);
            await monitoring.RaiseAsync(result.Success ? Severity.Critical : Severity.Warning, "payments",
                $"Неуспішна оплата {invoice.Number}: {reason}", $"Абонент {user.Phone}, канал {attempt.Channel}", ct);
            return CallbackOutcome.Declined;
        }

        attempt.Status = AttemptStatus.Succeeded;
        await ApplyPaidInvoiceAsync(invoice, user, attempt.Channel, result.ProviderTxId, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (result.ProviderTxId is not null)
        {
            // Паралельний callback уже зарахував цю операцію: спрацював унікальний індекс ExternalId.
            return CallbackOutcome.Duplicate;
        }
        return CallbackOutcome.Applied;
    }

    /// <summary>Оплата інвойсу на тариф з балансу/бонусів через Split Billing (Spec #7, рис. 3.3.1).</summary>
    public async Task PayFromBalanceAsync(int invoiceId, int userId, CancellationToken ct = default)
    {
        var invoice = await GetInvoiceAsync(invoiceId, userId, ct);
        if (invoice.Status != InvoiceStatus.Pending)
            throw new BillingException(ErrorCodes.InvoiceNotPending, "Інвойс уже сплачено або скасовано.");
        if (invoice.Purpose == InvoicePurpose.TopUp)
            throw new ValidationException("INVALID_CHANNEL", "Поповнення не можна оплатити з балансу.");
        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        var sub = invoice.Subscription!;
        var tx = await ledger.ChargeAsync(user, invoice.Amount, invoice.Description, sub.TariffId, sub.TariffVersion, invoice.Id, ct);
        tx.Description = invoice.Description;
        invoice.Status = InvoiceStatus.Paid;
        invoice.PaidAt = clock.Now();
        invoice.Channel = PaymentChannel.Balance;
        await tariffs.ActivateAsync(sub, user, ct);
        audit.Record(Actor.Of(user), AuditActions.InvoicePaid, nameof(Invoice), invoice.Id, $"{invoice.Number} з балансу/бонусів");
        await db.SaveChangesAsync(ct);
    }

    private async Task ApplyPaidInvoiceAsync(Invoice invoice, User user, PaymentChannel channel, string? externalId, CancellationToken ct)
    {
        var now = clock.Now();
        invoice.Status = InvoiceStatus.Paid;
        invoice.PaidAt = now;
        invoice.Channel = channel;

        if (invoice.Purpose == InvoicePurpose.TopUp)
        {
            user.Balance += invoice.Amount;
            var tx = new FinancialTransaction
            {
                UserId = user.Id, Type = TransactionType.TopUp, Channel = channel, Amount = invoice.Amount,
                MoneyAmount = invoice.Amount, BalanceAfter = user.Balance, Status = TransactionStatus.Completed,
                InvoiceId = invoice.Id, ExternalId = externalId, Description = $"Поповнення · {ChannelName(channel)}", CreatedAt = now,
            };
            db.Transactions.Add(tx);
            audit.Record(Actor.Of(user), AuditActions.TopUp, nameof(Invoice), invoice.Id, $"{invoice.Number}: +{invoice.Amount} ({channel})");
            await notifications.NotifyAsync(user, NotificationTypes.TopUp,
                new Dictionary<string, object?> { ["amount"] = invoice.Amount, ["balance"] = user.Balance }, ct);
            await bonuses.AccrueForTopUpAsync(user, tx, ct);
        }
        else
        {
            var sub = invoice.Subscription!;
            db.Transactions.Add(new FinancialTransaction
            {
                UserId = user.Id, Type = TransactionType.ExternalPayment, Channel = channel, Amount = invoice.Amount,
                MoneyAmount = 0, BalanceAfter = user.Balance, Status = TransactionStatus.Completed, InvoiceId = invoice.Id,
                ExternalId = externalId, TariffId = sub.TariffId, TariffVersion = sub.TariffVersion,
                Description = invoice.Description, CreatedAt = now,
            });
            audit.Record(Actor.Of(user), AuditActions.InvoicePaid, nameof(Invoice), invoice.Id, $"{invoice.Number} ({channel})");
            await notifications.NotifyAsync(user, NotificationTypes.InvoicePaid,
                new Dictionary<string, object?> { ["invoice"] = invoice.Number, ["amount"] = invoice.Amount }, ct);
            await tariffs.ActivateAsync(sub, user, ct);
        }
    }

    // ---------- Термінал і промокоди ----------

    /// <summary>Підтвердження оплати з термінального сервісу за кодом платежу (FR 2.4.6).</summary>
    public async Task<CallbackOutcome> ConfirmTerminalAsync(string terminalCode, decimal amount, string externalId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            throw new ValidationException("INVALID_EXTERNAL_ID", "Не вказано ідентифікатор операції терміналу.");
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.TerminalCode == terminalCode, ct)
                      ?? throw new NotFoundException(ErrorCodes.InvoiceNotFound, "Платіж з таким кодом не знайдено.");
        if (await db.Transactions.AnyAsync(t => t.ExternalId == externalId, ct))
            return CallbackOutcome.Duplicate;
        if (invoice.Status != InvoiceStatus.Pending)
            throw new BillingException(ErrorCodes.InvoiceNotPending, "Платіж уже оброблено.");
        if (amount != invoice.Amount)
            throw new BillingException(ErrorCodes.TerminalAmountMismatch, $"Сума {amount} не відповідає інвойсу ({invoice.Amount}).");
        var user = await db.Users.FirstAsync(u => u.Id == invoice.UserId, ct);
        db.PaymentAttempts.Add(new PaymentAttempt
        {
            InvoiceId = invoice.Id, Channel = PaymentChannel.Terminal, Status = AttemptStatus.Succeeded,
            ProviderTxId = externalId, CreatedAt = clock.Now(), CompletedAt = clock.Now(),
        });
        await ApplyPaidInvoiceAsync(invoice, user, PaymentChannel.Terminal, externalId, ct);
        await db.SaveChangesAsync(ct);
        return CallbackOutcome.Applied;
    }

    public async Task<FinancialTransaction> RedeemPromoAsync(int userId, string code, CancellationToken ct = default)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        var now = clock.Now();
        var promo = await db.PromoCodes.FirstOrDefaultAsync(p => p.Code == code, ct);
        if (promo is null || !promo.IsActive || promo.ExpiresAt <= now || promo.UsedCount >= promo.MaxUses)
            throw new BillingException(ErrorCodes.PromoInvalid, "Промокод недійсний або прострочений.");
        if (await db.PromoRedemptions.AnyAsync(r => r.PromoCodeId == promo.Id && r.UserId == userId, ct))
            throw new BillingException(ErrorCodes.PromoAlreadyUsed, "Ви вже використали цей промокод.");
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");

        user.Balance += promo.Amount;
        var tx = new FinancialTransaction
        {
            UserId = userId, Type = TransactionType.TopUp, Channel = PaymentChannel.Promo, Amount = promo.Amount,
            MoneyAmount = promo.Amount, BalanceAfter = user.Balance, Status = TransactionStatus.Completed,
            ExternalId = $"PROMO-{promo.Code}-{userId}", Description = $"Промокод {promo.Code}", CreatedAt = now,
        };
        db.Transactions.Add(tx);
        if (promo.BonusAmount > 0)
            bonuses.Grant(user, BonusType.Promo, promo.BonusAmount, 30, $"Промокод {promo.Code}", tx);
        promo.UsedCount++;
        db.PromoRedemptions.Add(new PromoRedemption { PromoCodeId = promo.Id, UserId = userId, Transaction = tx, CreatedAt = now });
        audit.Record(Actor.Of(user), AuditActions.TopUp, nameof(PromoCode), promo.Id, $"{promo.Code}: +{promo.Amount} грн, +{promo.BonusAmount} бонусів");
        await notifications.NotifyAsync(user, NotificationTypes.Promo,
            new Dictionary<string, object?> { ["code"] = promo.Code, ["amount"] = promo.Amount, ["bonus"] = promo.BonusAmount.ToString("0.##") }, ct);
        await db.SaveChangesAsync(ct);
        return tx;
    }

    // ---------- Повернення коштів ----------

    /// <summary>Попередній аналіз рефанду для екрана підтвердження (NFR-U-3).</summary>
    public async Task<RefundPreview> PreviewRefundAsync(int transactionId, CancellationToken ct = default)
    {
        var tx = await db.Transactions.FindAsync([transactionId], ct)
                 ?? throw new NotFoundException(ErrorCodes.TransactionNotFound, "Транзакцію не знайдено.");
        var linked = await bonuses.LinkedToTransactionAsync(tx.Id, ct);
        var user = await db.Users.FirstAsync(u => u.Id == tx.UserId, ct);
        var toCancel = linked.Where(e => e.Status == BonusStatus.Active).Sum(e => e.Remaining);

        string? code = null, reason = null;
        if (tx.Status == TransactionStatus.Refunded)
            (code, reason) = (ErrorCodes.RefundNotAllowed, "Транзакцію вже повернуто.");
        else if (tx.Type is not (TransactionType.TopUp or TransactionType.ExternalPayment) || tx.Channel is PaymentChannel.Promo or null)
            (code, reason) = (ErrorCodes.RefundNotAllowed, "Повернення можливе лише для поповнень і зовнішніх оплат.");
        else if (!BonusPolicy.CanCancel(linked))
            (code, reason) = (ErrorCodes.RefundBlockedBonusSpent,
                "Бонуси, нараховані за цю операцію, вже витрачено — їх неможливо скасувати, тому рефанд заблоковано.");
        else if (tx.Type == TransactionType.TopUp && user.Balance < tx.Amount)
            (code, reason) = (ErrorCodes.RefundBlockedBalanceUsed,
                $"На балансі {Money.Format(user.Balance)} — менше за суму повернення {Money.Format(tx.Amount)}.");
        return new RefundPreview(tx, linked, code is null ? toCancel : 0, code is null, code, reason);
    }

    /// <summary>
    /// Повернення коштів з каскадним скасуванням бонусів (рис. 3.3.3, FR 1.4.1–1.4.4): спочатку
    /// перевіряються та скасовуються пов'язані бонуси, лише потім створюється рефанд. Якщо провайдер
    /// відмовив — стан не змінюється (часткове повернення неможливе, NFR-R-4).
    /// </summary>
    public async Task<FinancialTransaction> RefundAsync(int transactionId, string reason, Actor actor, CancellationToken ct = default)
    {
        if (!actor.IsAdmin && !actor.IsSupport)
            throw new BillingException(ErrorCodes.RefundNotAllowed, "Недостатньо прав для повернення коштів.");
        var preview = await PreviewRefundAsync(transactionId, ct);
        var tx = preview.Transaction;
        if (actor.IsSupport)
        {
            var cap = await settings.GetDecimalAsync(SettingKeys.SupportRefundCap, ct);
            if (tx.Amount > cap)
                throw new BillingException(ErrorCodes.RefundLimitExceeded,
                    $"Оператор підтримки може повертати до {Money.Format(cap)}. Ескалюйте адміністратору.");
        }
        if (!preview.CanRefund)
        {
            audit.Record(actor, AuditActions.RefundBlocked, nameof(FinancialTransaction), tx.Id, preview.BlockReason ?? "");
            await db.SaveChangesAsync(ct);
            throw new BillingException(preview.BlockCode!, preview.BlockReason!);
        }

        if (tx.Channel is PaymentChannel.Card or PaymentChannel.GooglePay or PaymentChannel.ApplePay or PaymentChannel.Crypto)
        {
            var providerResult = await gateway.RefundAsync(tx.ExternalId ?? "", tx.Amount, $"refund-{tx.Id}", ct);
            if (!providerResult.Success)
            {
                await monitoring.RaiseAsync(Severity.Critical, "payments.refund",
                    $"Провайдер відхилив повернення за транзакцією №{tx.Id}", providerResult.Error ?? "", ct);
                throw new BillingException(ErrorCodes.RefundProviderFailed,
                    "Платіжний провайдер не підтвердив повернення. Баланс і бонуси не змінено.");
            }
        }

        var user = await db.Users.FirstAsync(u => u.Id == tx.UserId, ct);
        var cancelled = bonuses.CancelLinked(preview.LinkedBonuses, tx.Id, $"Скасування через рефанд №{tx.Id}");
        if (tx.Type == TransactionType.TopUp) user.Balance -= tx.Amount;
        tx.Status = TransactionStatus.Refunded;
        var refund = new FinancialTransaction
        {
            UserId = user.Id, Type = TransactionType.Refund, Channel = tx.Channel, Amount = tx.Amount,
            MoneyAmount = tx.Type == TransactionType.TopUp ? tx.Amount : 0, BonusAmount = cancelled,
            BalanceAfter = user.Balance, Status = TransactionStatus.Completed, RelatedTransactionId = tx.Id,
            InvoiceId = tx.InvoiceId, Description = $"Повернення за №{tx.Id}: {reason}".Trim(), CreatedAt = clock.Now(),
        };
        db.Transactions.Add(refund);

        if (tx.Type == TransactionType.ExternalPayment && tx.InvoiceId is not null)
        {
            var sub = await db.Subscriptions.FirstOrDefaultAsync(s => db.Invoices.Any(i => i.Id == tx.InvoiceId && i.SubscriptionId == s.Id), ct);
            if (sub is { Status: SubscriptionStatus.Active })
            {
                sub.Status = SubscriptionStatus.Cancelled;
                sub.EndAt = clock.Now();
            }
        }
        if (cancelled > 0)
            audit.Record(actor, AuditActions.BonusCancelled, nameof(FinancialTransaction), tx.Id, $"-{cancelled} бонусів");
        audit.Record(actor, AuditActions.Refund, nameof(FinancialTransaction), tx.Id, $"{tx.Amount} грн; {reason}");
        await notifications.NotifyAsync(user, NotificationTypes.Refund,
            new Dictionary<string, object?> { ["amount"] = tx.Amount, ["transaction"] = tx.Id, ["bonus"] = cancelled.ToString("0.##") }, ct);
        await db.SaveChangesAsync(ct);
        return refund;
    }

    /// <summary>Ручне коригування балансу адміністратором (з обов'язковим аудитом).</summary>
    public async Task<FinancialTransaction> AdjustBalanceAsync(int userId, decimal delta, string reason, Actor actor, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw new BillingException(ErrorCodes.RefundNotAllowed, "Лише адміністратор може коригувати баланс.");
        if (delta == 0 || Math.Abs(delta) > Money.MaxTopUp || decimal.Round(delta, 2) != delta)
            throw new ValidationException(ErrorCodes.InvalidAmount, "Некоректна сума коригування.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("REASON_REQUIRED", "Вкажіть причину коригування.");
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента не знайдено.");
        user.Balance += delta;
        var tx = new FinancialTransaction
        {
            UserId = userId, Type = TransactionType.Adjustment, Amount = Math.Abs(delta), MoneyAmount = delta,
            BalanceAfter = user.Balance, Status = TransactionStatus.Completed, Description = $"Коригування: {reason}", CreatedAt = clock.Now(),
        };
        db.Transactions.Add(tx);
        audit.Record(actor, AuditActions.BalanceAdjusted, nameof(User), userId, FormattableString.Invariant($"{delta:+0.00;-0.00} грн: {reason}"));
        await db.SaveChangesAsync(ct);
        return tx;
    }

    public static string ChannelName(PaymentChannel c) => c switch
    {
        PaymentChannel.Card => "Банківська картка",
        PaymentChannel.GooglePay => "Google Pay",
        PaymentChannel.ApplePay => "Apple Pay",
        PaymentChannel.Terminal => "Термінал",
        PaymentChannel.Promo => "Промокод",
        PaymentChannel.Balance => "Баланс",
        PaymentChannel.Crypto => "Криптовалюта",
        _ => c.ToString(),
    };

    private async Task<string> NewTerminalCodeAsync(CancellationToken ct)
    {
        while (true)
        {
            var code = RandomNumberGenerator.GetInt32(10_000_000, 99_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!await db.Invoices.AnyAsync(i => i.TerminalCode == code, ct)) return code;
        }
    }
}
