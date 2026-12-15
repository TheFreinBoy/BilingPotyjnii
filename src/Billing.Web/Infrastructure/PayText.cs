using System.Text.RegularExpressions;
using Billing.Core.Payments;

namespace Billing.Web.Infrastructure;

/// <summary>
/// Опис інвойсів і операцій мовою інтерфейсу. Старі записи мали сирі назви каналів
/// («Поповнення рахунку (Crypto)»), тому опис поповнення будується з каналу, а не з тексту.
/// </summary>
public static partial class PayText
{
    public static string Invoice(Invoice i, Text t) =>
        i.Purpose == InvoicePurpose.TopUp && i.Channel is { } ch ? t["pay.invoice.topup", t.Enum(ch)] : RawChannel(i.Description, t);

    public static string Transaction(FinancialTransaction tx, Text t) =>
        tx.Type == TransactionType.TopUp && tx.Channel is { } ch && tx.Description.StartsWith("Поповнення ·", StringComparison.Ordinal)
            ? t["pay.tx.topup", t.Enum(ch)]
            : RawChannel(tx.Description, t);

    /// <summary>Замінює «(Card)», «(Crypto)» тощо в старих описах на назву каналу.</summary>
    private static string RawChannel(string text, Text t) =>
        ChannelInParens().Replace(text, m => Enum.TryParse<PaymentChannel>(m.Groups[1].Value, out var c) ? $"· {t.Enum(c)}" : m.Value);

    [GeneratedRegex(@"\((Card|GooglePay|ApplePay|Terminal|Promo|Balance|Crypto)\)")]
    private static partial Regex ChannelInParens();
}
