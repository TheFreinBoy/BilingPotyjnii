using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Billing.Core.Common;

namespace Billing.Web.Infrastructure;

/// <summary>
/// Локалізація інтерфейсу (NFR-U-4, Spec #28): текстові ресурси винесено з коду у файли
/// Resources/i18n/{culture}/*.json. Файли одного мовного каталогу об'єднуються.
/// Якщо ключа немає в англійській версії — показується українська, далі сам ключ.
/// </summary>
public sealed class Text
{
    public const string DefaultCulture = "uk";
    public static readonly string[] Cultures = ["uk", "en"];

    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _byCulture = new();

    public Text(IWebHostEnvironment env)
    {
        var root = Path.Combine(env.ContentRootPath, "Resources", "i18n");
        foreach (var culture in Cultures)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            var dir = Path.Combine(root, culture);
            if (Directory.Exists(dir))
                foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
                    foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [])
                        dict[k] = v;
            _byCulture[culture] = dict;
        }
    }

    public static string Culture => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "en" ? "en" : "uk";

    public string this[string key] =>
        _byCulture.TryGetValue(Culture, out var d) && d.TryGetValue(key, out var v) ? v
        : _byCulture[DefaultCulture].TryGetValue(key, out var uk) ? uk
        : key;

    public string this[string key, params object?[] args] => string.Format(CultureInfo.CurrentCulture, this[key], args);

    /// <summary>Повідомлення бізнес-помилки мовою інтерфейсу (за кодом), інакше — текст з бізнес-рівня.</summary>
    public string Error(BillingException e)
    {
        if (Culture == DefaultCulture) return e.Message;
        var key = "error." + e.Code;
        var text = this[key];
        return text == key ? e.Message : text;
    }

    public string Enum<T>(T value) where T : struct, System.Enum => this[$"enum.{typeof(T).Name}.{value}"];

    /// <summary>Переклад для конкретної мови без запасних варіантів (null, якщо немає).</summary>
    public string? Get(string culture, string key) =>
        _byCulture.TryGetValue(culture, out var d) && d.TryGetValue(key, out var v) ? v : null;

    /// <summary>Пояснення рекомендації мовою інтерфейсу (ключі reco.reason.*).</summary>
    public string Reason(IEnumerable<Billing.Core.Recommendations.ReasonPart> parts) =>
        Billing.Core.Recommendations.ReasonPart.Join(parts, key => Get(Culture, key) ?? Get(DefaultCulture, key), Fmt.Money);

    public bool Has(string key) => _byCulture[DefaultCulture].ContainsKey(key);

    public IReadOnlyCollection<string> Keys(string culture) => _byCulture[culture].Keys;
}
