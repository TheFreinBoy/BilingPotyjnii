using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Payments;

/// <summary>Активи, які приймає симульований крипто-провайдер. Рахунок абонента завжди в гривні (Spec 2.4).</summary>
public enum CryptoAsset { USDT = 0, BTC = 1, ETH = 2 }

public enum CryptoInvoiceStatus { Pending = 0, Paid = 1, Expired = 2 }

/// <summary>
/// Крипто-рахунок симулятора: сума в гривні фіксується за курсом на 15 хвилин, абонент переказує
/// еквівалент на демо-адресу, провайдер повідомляє білінг callback-ом. Баланс зараховується в гривні.
/// </summary>
public class CryptoInvoice
{
    public int Id { get; set; }
    public int InvoiceId { get; set; }
    public int PaymentAttemptId { get; set; }
    public int UserId { get; set; }
    public CryptoAsset Asset { get; set; }
    /// <summary>Сума зарахування, грн.</summary>
    public decimal AmountUah { get; set; }
    /// <summary>Зафіксований курс: грн за 1 одиницю активу.</summary>
    public decimal Rate { get; set; }
    /// <summary>Сума до сплати в активі (округлено вгору до точності активу).</summary>
    public decimal CryptoAmount { get; set; }
    /// <summary>Детермінована демо-адреса з префіксом SIM — не справжній гаманець.</summary>
    public string Address { get; set; } = "";
    public CryptoInvoiceStatus Status { get; set; }
    public string? TxHash { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

/// <summary>Поповнення через симульованого крипто-провайдера (канал «Криптовалюта»).</summary>
public sealed class CryptoPaymentService(
    IBillingDb db,
    PaymentService payments,
    SettingsService settings,
    IAuditLog audit,
    TimeProvider clock)
{
    public static readonly TimeSpan RateHold = TimeSpan.FromMinutes(15);

    /// <summary>Демо-курси за замовчуванням, грн за 1 одиницю.</summary>
    public static readonly IReadOnlyDictionary<CryptoAsset, decimal> DefaultRates = new Dictionary<CryptoAsset, decimal>
    {
        [CryptoAsset.USDT] = 41.5m,
        [CryptoAsset.BTC] = 4_200_000m,
        [CryptoAsset.ETH] = 150_000m,
    };

    public static string RateKey(CryptoAsset asset) => $"crypto.rate.{asset.ToString().ToLowerInvariant()}";

    /// <summary>Кількість знаків після коми, з якою провайдер приймає актив.</summary>
    public static int Precision(CryptoAsset asset) => asset == CryptoAsset.USDT ? 2 : 8;

    public static string Network(CryptoAsset asset) => asset switch
    {
        CryptoAsset.USDT => "TRC-20",
        CryptoAsset.BTC => "Bitcoin",
        _ => "Ethereum",
    };

    /// <summary>Гривні → актив, округлення вгору до точності активу (абонент не недоплачує).</summary>
    public static decimal ToCrypto(decimal amountUah, decimal rate, CryptoAsset asset)
    {
        if (rate <= 0) throw new ValidationException(ErrorCodes.InvalidSettings, "Курс має бути додатним.");
        var factor = Pow10(Precision(asset));
        return Math.Ceiling(amountUah / rate * factor) / factor;
    }

    /// <summary>Актив → гривні за курсом, до копійок.</summary>
    public static decimal ToUah(decimal cryptoAmount, decimal rate) => Money.Round(cryptoAmount * rate);

    private static decimal Pow10(int n)
    {
        decimal f = 1;
        for (var i = 0; i < n; i++) f *= 10;
        return f;
    }

    /// <summary>Детермінована демо-адреса: однакова для того самого інвойсу, явно позначена як симуляція.</summary>
    public static string DemoAddress(CryptoAsset asset, string invoiceNumber)
    {
        var hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{asset}:{invoiceNumber}"))).ToLowerInvariant();
        return asset switch
        {
            CryptoAsset.USDT => $"SIM-TRC20-{hex[..28]}",
            CryptoAsset.BTC => $"SIM-BTC-{hex[..30]}",
            _ => $"SIM-ETH-0x{hex[..32]}",
        };
    }

    public async Task<decimal> RateAsync(CryptoAsset asset, CancellationToken ct = default)
    {
        var v = await settings.GetDecimalAsync(RateKey(asset), ct);
        return v > 0 ? v : DefaultRates[asset];
    }

    public async Task<IReadOnlyDictionary<CryptoAsset, decimal>> RatesAsync(CancellationToken ct = default)
    {
        var result = new Dictionary<CryptoAsset, decimal>();
        foreach (var a in Enum.GetValues<CryptoAsset>()) result[a] = await RateAsync(a, ct);
        return result;
    }

    /// <summary>Адміністратор змінює демо-курс; зміна фіксується в аудиті.</summary>
    public async Task SetRateAsync(CryptoAsset asset, decimal rate, Actor actor, CancellationToken ct = default)
    {
        if (rate <= 0 || rate > 100_000_000m || decimal.Round(rate, 4) != rate)
            throw new ValidationException(ErrorCodes.InvalidSettings, "Курс: додатне число, до 4 знаків після коми.");
        var old = await RateAsync(asset, ct);
        var key = RateKey(asset);
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
        var value = rate.ToString(CultureInfo.InvariantCulture);
        if (s is null) db.Settings.Add(new SystemSetting { Key = key, Value = value });
        else s.Value = value;
        audit.Record(actor, AuditActions.CryptoRateChanged, nameof(SystemSetting), key,
            $"{asset}: {old.ToString(CultureInfo.InvariantCulture)} → {value} грн");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Створює (або повертає за тим самим ключем) інвойс поповнення каналом «Криптовалюта», спробу оплати
    /// та крипто-рахунок із зафіксованим на 15 хвилин курсом.
    /// </summary>
    public async Task<CryptoInvoice> CreateAsync(int userId, decimal amountUah, CryptoAsset asset, string idemKey, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(asset)) throw new ValidationException("INVALID_ASSET", "Непідтримуваний актив.");
        var invoice = await payments.CreateTopUpInvoiceAsync(userId, amountUah, PaymentChannel.Crypto, idemKey, ct);
        var existing = await db.CryptoInvoices.FirstOrDefaultAsync(c => c.InvoiceId == invoice.Id, ct);
        if (existing is not null) return existing;
        if (invoice.Status != InvoiceStatus.Pending)
            throw new BillingException(ErrorCodes.InvoiceNotPending, "Інвойс уже оброблено.");

        var now = clock.Now();
        var rate = await RateAsync(asset, ct);
        var attempt = new PaymentAttempt { InvoiceId = invoice.Id, Channel = PaymentChannel.Crypto, Status = AttemptStatus.Pending, CreatedAt = now };
        db.PaymentAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        var crypto = new CryptoInvoice
        {
            InvoiceId = invoice.Id, PaymentAttemptId = attempt.Id, UserId = userId, Asset = asset, AmountUah = invoice.Amount,
            Rate = rate, CryptoAmount = ToCrypto(invoice.Amount, rate, asset), Address = DemoAddress(asset, invoice.Number),
            Status = CryptoInvoiceStatus.Pending, CreatedAt = now, ExpiresAt = now + RateHold,
        };
        db.CryptoInvoices.Add(crypto);
        audit.Record(new Actor(userId, $"user {userId}", UserRole.Subscriber), AuditActions.InvoiceCreated, nameof(CryptoInvoice), invoice.Id,
            FormattableString.Invariant($"{invoice.Number}: {invoice.Amount} грн = {crypto.CryptoAmount} {asset} за курсом {rate}"));
        await db.SaveChangesAsync(ct);
        return crypto;
    }

    public async Task<CryptoInvoice> GetAsync(int id, int userId, CancellationToken ct = default) =>
        await db.CryptoInvoices.FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, ct)
        ?? throw new NotFoundException(ErrorCodes.InvoiceNotFound, "Крипто-рахунок не знайдено.");

    public Task<CryptoInvoice?> ForInvoiceAsync(int invoiceId, int userId, CancellationToken ct = default) =>
        db.CryptoInvoices.FirstOrDefaultAsync(c => c.InvoiceId == invoiceId && c.UserId == userId, ct);

    /// <summary>Статус з урахуванням часу: неоплачений рахунок після строку фіксації курсу — прострочений.</summary>
    public CryptoInvoiceStatus EffectiveStatus(CryptoInvoice c) =>
        c.Status == CryptoInvoiceStatus.Pending && clock.Now() > c.ExpiresAt ? CryptoInvoiceStatus.Expired : c.Status;

    /// <summary>
    /// Callback крипто-провайдера про надходження (підпис перевіряє веб-рівень, як для карток).
    /// Прострочений рахунок відхиляється; сума в активі має покривати рахунок; далі — спільний ідемпотентний
    /// шлях <see cref="PaymentService.HandleGatewayResultAsync"/>: повторний callback з тим самим хешем не зараховується.
    /// </summary>
    public async Task<CallbackOutcome> HandleDepositAsync(int cryptoInvoiceId, string txHash, decimal cryptoAmount, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(txHash) || txHash.Length > 100)
            throw new ValidationException("INVALID_TX", "Некоректний ідентифікатор транзакції.");
        var c = await db.CryptoInvoices.FirstOrDefaultAsync(x => x.Id == cryptoInvoiceId, ct)
                ?? throw new NotFoundException(ErrorCodes.InvoiceNotFound, "Крипто-рахунок не знайдено.");
        var providerTxId = $"CRYPTO-{txHash}";

        // Інвойс скасовано абонентом: надходження не зараховується, подія — в аудит (той самий шлях, що й для карток).
        if (await db.Invoices.AnyAsync(i => i.Id == c.InvoiceId && i.Status == InvoiceStatus.Cancelled, ct))
            return await payments.HandleGatewayResultAsync(new GatewayResult(c.PaymentAttemptId, true, providerTxId, c.AmountUah, null), ct);

        if (c.Status == CryptoInvoiceStatus.Pending && EffectiveStatus(c) == CryptoInvoiceStatus.Expired)
        {
            c.Status = CryptoInvoiceStatus.Expired;
            var attempt = await db.PaymentAttempts.FirstAsync(a => a.Id == c.PaymentAttemptId, ct);
            if (attempt.Status == AttemptStatus.Pending)
            {
                attempt.Status = AttemptStatus.Failed;
                attempt.Error = "Строк фіксації курсу минув";
                attempt.CompletedAt = clock.Now();
            }
            audit.Record(Actor.System("crypto"), AuditActions.PaymentFailed, nameof(CryptoInvoice), c.InvoiceId,
                $"прострочений крипто-рахунок, tx {txHash}");
            await db.SaveChangesAsync(ct);
            return CallbackOutcome.Declined;
        }
        if (c.Status == CryptoInvoiceStatus.Expired) return CallbackOutcome.Declined;

        var success = cryptoAmount >= c.CryptoAmount;
        var result = await payments.HandleGatewayResultAsync(new GatewayResult(c.PaymentAttemptId, success,
            success ? providerTxId : null, c.AmountUah, success ? null : "Надійшло менше, ніж потрібно за рахунком"), ct);
        if (result == CallbackOutcome.Applied)
        {
            c.Status = CryptoInvoiceStatus.Paid;
            c.TxHash = txHash;
            await db.SaveChangesAsync(ct);
        }
        return result;
    }

    /// <summary>Хеш «транзакції» симулятора — детермінований для рахунку, тож повторна доставка має той самий хеш.</summary>
    public static string SimulatedTxHash(CryptoInvoice c) =>
        "sim" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"tx:{c.Id}:{c.Address}"))).ToLowerInvariant()[..40];
}
