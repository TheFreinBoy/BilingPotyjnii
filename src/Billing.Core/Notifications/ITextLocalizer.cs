namespace Billing.Core.Notifications;

/// <summary>
/// Порт локалізації текстів, що формуються поза HTTP-запитом (фонові сповіщення):
/// повертає шаблон за мовою абонента та ключем або null, якщо перекладу немає.
/// </summary>
public interface ITextLocalizer
{
    string? Get(string language, string key);
}
