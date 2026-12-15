using Billing.Core.Accounts;
using Billing.Core.Notifications;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Центр сповіщень у веб-кабінеті та канали доставки SMS/Push (Spec #18).</summary>
public class NotificationsModel(NotificationCenter center, ProfileService profiles) : AppPage
{
    public List<Notification> Items { get; private set; } = [];
    public User Me { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Items = await center.ListAsync(UserId);
        Me = await profiles.GetAsync(UserId);
    }

    public async Task<IActionResult> OnPostReadAllAsync()
    {
        await center.MarkAllReadAsync(UserId);
        Flash(T["cabinet.notif.allRead"]);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPreferencesAsync(bool sms, bool push)
    {
        await center.SetPreferencesAsync(UserId, sms, push);
        Flash(T["notif.prefs.saved"]);
        return RedirectToPage();
    }
}
