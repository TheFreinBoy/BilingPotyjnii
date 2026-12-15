using Billing.Core.Accounts;
using Billing.Core.Notifications;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Dev;

/// <summary>
/// Журнал SMS/Push/e-mail симульованого провайдера (навчальне середовище). У продакшені вимикається
/// налаштуванням Dev:SmsInbox=false — там доставка йде через реального провайдера.
/// </summary>
public class SmsModel(NotificationCenter center, IConfiguration config) : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Phone { get; set; }
    public List<Notification> Messages { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!config.GetValue("Dev:SmsInbox", true)) return NotFound();
        var recipient = PhoneNumber.TryNormalize(Phone, out var p) ? p : null;
        Messages = await center.OutboxAsync(recipient, 50);
        return Page();
    }
}
