using System.Globalization;
using Billing.Core.Common;

namespace Billing.Core.Recommendations;

/// <summary>
/// Одна частина пояснення рекомендації: ключ локалізації + аргументи (числа, суми).
/// Текст мовою абонента формує шар інтерфейсу; <see cref="Fallback"/> — український текст для журналів і тестів.
/// </summary>
public sealed record ReasonPart(string Key, IReadOnlyList<object> Args)
{
    public const string Fits = "reco.reason.fits";
    public const string Extra = "reco.reason.extra";
    public const string Roaming = "reco.reason.roaming";
    public const string DataReserve = "reco.reason.dataReserve";
    public const string Cheaper = "reco.reason.cheaper";

    /// <summary>Українські шаблони за замовчуванням (ті самі, що в Resources/i18n/uk/staff2.json).</summary>
    public static readonly IReadOnlyDictionary<string, string> Ukrainian = new Dictionary<string, string>
    {
        [Fits] = "усе ваше споживання вміщується в пакет ({0} ГБ, {1} хв)",
        [Extra] = "доплата поза пакетом {0}",
        [Roaming] = "роумінг {0}",
        [DataReserve] = "запас інтернету вдвічі більший за ваше споживання",
        [Cheaper] = "дешевше за поточний тариф на {0}",
    };

    /// <summary>Підставляє аргументи в шаблон: суми — через <paramref name="money"/> (типово <see cref="Money.Format"/>), решта — інваріантно.</summary>
    public string Format(string template, Func<decimal, string>? money = null) =>
        string.Format(CultureInfo.InvariantCulture, template, Args.Select(a => a switch
        {
            decimal d => (money ?? Money.Format)(d),
            double x => x.ToString("0.#", CultureInfo.InvariantCulture),
            _ => (object)(a?.ToString() ?? ""),
        }).ToArray());

    public string Fallback => Format(Ukrainian.TryGetValue(Key, out var t) ? t : Key);

    /// <summary>Пояснення з частин; <paramref name="lookup"/> повертає шаблон за ключем (null → український).</summary>
    public static string Join(IEnumerable<ReasonPart> parts, Func<string, string?>? lookup = null, Func<decimal, string>? money = null) =>
        string.Join("; ", parts.Select(p => p.Format(lookup?.Invoke(p.Key) ?? (Ukrainian.TryGetValue(p.Key, out var t) ? t : p.Key), money)));
}
