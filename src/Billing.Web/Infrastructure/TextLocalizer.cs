using Billing.Core.Notifications;

namespace Billing.Web.Infrastructure;

/// <summary>Адаптер порту локалізації для фонових сповіщень: тексти беруться з Resources/i18n мовою абонента.</summary>
public sealed class TextLocalizer(Text text) : ITextLocalizer
{
    public string? Get(string language, string key) =>
        text.Get(Text.Cultures.Contains(language) ? language : Text.DefaultCulture, key);
}
