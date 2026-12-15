using Billing.Core.Notifications;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Центр сповіщень у веб-кабінеті (Spec #18).</summary>
public class NotificationsModel(NotificationCenter center) : AppPage
{
    public List<Notification> Items { get; private set; } = [];

    public async Task OnGetAsync() => Items = await center.ListAsync(UserId);

    public async Task<IActionResult> OnPostReadAllAsync()
    {
        await center.MarkAllReadAsync(UserId);
        Flash(T["cabinet.notif.allRead"]);
        return RedirectToPage();
    }
}
