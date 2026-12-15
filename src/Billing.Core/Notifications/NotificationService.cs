using Billing.Core.Accounts;
using Billing.Core.Common;

namespace Billing.Core.Notifications;

/// <summary>Повідомлення, передане адаптеру доставки (SMS/Push/e-mail провайдер).</summary>
public sealed record OutgoingMessage(NotificationChannel Channel, string Recipient, int? UserId, string Title, string Body);

/// <summary>Порт рівня інтеграцій: фактична доставка SMS/Push делегується зовнішньому сервісу.</summary>
public interface INotificationSender
{
    Task SendAsync(OutgoingMessage message, CancellationToken ct = default);
}

public sealed record NotificationTemplate(string Title, string Body, bool Sms = true);

/// <summary>Шаблони сповіщень (зберігаються в конфігурації, тут — значення за замовчуванням).</summary>
public sealed class NotificationTemplates
{
    public Dictionary<string, NotificationTemplate> Items { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [NotificationTypes.TopUp] = new("Рахунок поповнено", "Ваш рахунок поповнено на {amount}. Баланс: {balance}."),
        [NotificationTypes.PaymentFailed] = new("Оплата неуспішна", "Оплата інвойсу {invoice} на {amount} не пройшла: {reason}. Спробуйте ще раз."),
        [NotificationTypes.InvoicePaid] = new("Інвойс сплачено", "Інвойс {invoice} на {amount} сплачено.", false),
        [NotificationTypes.InvoiceCancelled] = new("Рахунок скасовано", "Рахунок {invoice} на {amount} скасовано. Оплати за ним більше не приймаються.", false),
        [NotificationTypes.TariffActivated] = new("Тариф активовано", "Тариф «{tariff}» активний до {until}."),
        [NotificationTypes.TariffRenewed] = new("Тариф продовжено", "Тариф «{tariff}» автоматично продовжено до {until}. Списано {amount}."),
        [NotificationTypes.TariffRenewFailed] = new("Не вдалося продовжити тариф", "Недостатньо коштів для продовження тарифу «{tariff}» ({amount}). Поповніть рахунок."),
        [NotificationTypes.TariffExpired] = new("Тариф завершився", "Період дії тарифу «{tariff}» завершено."),
        [NotificationTypes.TariffScheduled] = new("Перехід заплановано", "Перехід на тариф «{tariff}» заплановано на {from}.", false),
        [NotificationTypes.ChargeFailed] = new("Невдале списання", "Не вдалося списати {amount} за «{service}»: недостатньо коштів."),
        [NotificationTypes.BonusAccrued] = new("Нараховано бонуси", "Вам нараховано {points} бонусів за акцією «{promotion}». Діють до {until}.", false),
        [NotificationTypes.BonusExchanged] = new("Бонуси обміняно", "Обміняно {points} бонусів на «{offer}».", false),
        [NotificationTypes.LimitWarning] = new("Наближення до ліміту", "Ви використали {percent}% місячного ліміту інтернету ({used} з {limit} МБ)."),
        [NotificationTypes.LimitExceeded] = new("Ліміт вичерпано", "Місячний ліміт інтернету {limit} МБ вичерпано. Споживання заблоковано до кінця місяця або зміни ліміту."),
        [NotificationTypes.DailyLimitWarning] = new("Наближення до добового ліміту", "Сьогодні ви використали {percent}% добового ліміту інтернету ({used} з {limit} МБ)."),
        [NotificationTypes.DailyLimitExceeded] = new("Добовий ліміт вичерпано", "Добовий ліміт інтернету {limit} МБ вичерпано. Споживання відновиться завтра або після зміни ліміту."),
        [NotificationTypes.Refund] = new("Повернення коштів", "Повернення {amount} за операцією №{transaction} виконано. Скасовано бонусів: {bonus}."),
        [NotificationTypes.TicketResolved] = new("Звернення вирішено", "Ваше звернення №{ticket} «{subject}» вирішено: {resolution}"),
        [NotificationTypes.TicketCreated] = new("Звернення зареєстровано", "Звернення №{ticket} «{subject}» зареєстровано. Ми відповімо найближчим часом.", false),
        [NotificationTypes.BetterTariff] = new("Є вигідніший тариф", "Тариф «{tariff}» обійдеться вам у {cost} на місяць замість {current}: {reason}.", false),
        [NotificationTypes.Promo] = new("Промокод активовано", "Промокод {code} активовано: +{amount} на рахунок, +{bonus} бонусів.", false),
    };

    public NotificationTemplate Get(string type) =>
        Items.TryGetValue(type, out var t) ? t : new NotificationTemplate(type, type, false);
}

public static class NotificationTypes
{
    public const string TopUp = "topup";
    public const string PaymentFailed = "payment_failed";
    public const string InvoicePaid = "invoice_paid";
    public const string InvoiceCancelled = "invoice_cancelled";
    public const string TariffActivated = "tariff_activated";
    public const string TariffRenewed = "tariff_renewed";
    public const string TariffRenewFailed = "tariff_renew_failed";
    public const string TariffExpired = "tariff_expired";
    public const string TariffScheduled = "tariff_scheduled";
    public const string ChargeFailed = "charge_failed";
    public const string BonusAccrued = "bonus_accrued";
    public const string BonusExchanged = "bonus_exchanged";
    public const string LimitWarning = "limit_warning";
    public const string LimitExceeded = "limit_exceeded";
    public const string DailyLimitWarning = "daily_limit_warning";
    public const string DailyLimitExceeded = "daily_limit_exceeded";
    public const string Refund = "refund";
    public const string TicketResolved = "ticket_resolved";
    public const string TicketCreated = "ticket_created";
    public const string BetterTariff = "better_tariff";
    public const string Promo = "promo";
    public const string Otp = "otp";
}

/// <summary>
/// Модуль сповіщень: завжди створює запис у центрі сповіщень кабінету та, якщо шаблон цього вимагає,
/// передає SMS і/або Push адаптеру доставки — відповідно до налаштувань абонента (SmsEnabled/PushEnabled).
/// </summary>
public sealed class NotificationService(
    IBillingDb db, INotificationSender sender, NotificationTemplates templates, TimeProvider clock, ITextLocalizer? localizer = null,
    IWebPushQueue? webPush = null)
{
    public static string Render(string text, IReadOnlyDictionary<string, object?> args)
    {
        foreach (var (k, v) in args)
            text = text.Replace("{" + k + "}", v switch
            {
                decimal d => Money.Format(d),
                DateTime dt => dt.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture),
                _ => v?.ToString() ?? "",
            });
        return text;
    }

    /// <summary>Шаблон мовою абонента (ключ локалізації) або null — тоді береться український шаблон.</summary>
    public string? Localize(string? language, string key) =>
        localizer is null || string.IsNullOrEmpty(language) ? null : localizer.Get(language, key);

    /// <summary>Надсилає сповіщення абоненту. Запис центру сповіщень зберігається разом з поточною операцією.</summary>
    public async Task NotifyAsync(User user, string type, IReadOnlyDictionary<string, object?> args, CancellationToken ct = default)
    {
        var template = templates.Get(type);
        var title = Render(Localize(user.Language, $"notif.{type}.title") ?? template.Title, args);
        var body = Render(Localize(user.Language, $"notif.{type}.body") ?? template.Body, args);
        db.Notifications.Add(new Notification
        {
            UserId = user.Id, Channel = NotificationChannel.InApp, Type = type,
            Title = title, Body = body, CreatedAt = clock.Now(),
        });
        if (!template.Sms) return;
        if (user.SmsEnabled)
            await sender.SendAsync(new OutgoingMessage(NotificationChannel.Sms, user.Phone, user.Id, title, body), ct);
        if (user.PushEnabled)
        {
            await sender.SendAsync(new OutgoingMessage(NotificationChannel.Push, user.Phone, user.Id, title, body), ct);
            // Справжній Web Push на всі підписані пристрої (працює й без відкритої вкладки).
            webPush?.Enqueue(new WebPushMessage(user.Id, title, body, "/Cabinet/Notifications", "bp-" + type));
        }
    }

    /// <summary>SMS без запису в центр сповіщень (одноразові коди — абонента може ще не існувати).</summary>
    public Task SendEmailAsync(string email, string subject, string text, CancellationToken ct = default) =>
        sender.SendAsync(new OutgoingMessage(NotificationChannel.Email, email, null, subject, text), ct);

    public Task SendSmsAsync(string phone, string text, CancellationToken ct = default) =>
        sender.SendAsync(new OutgoingMessage(NotificationChannel.Sms, phone, null, "SMS", text), ct);
}
