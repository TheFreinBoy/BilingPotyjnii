using Billing.Core.Administration;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Моніторинг критичних подій та алертів (Spec #25, NFR-R).</summary>
public class MonitoringModel(AdminService admin, MonitoringService monitoring, IAuditLog audit) : AppPage
{
    [BindProperty(SupportsGet = true)] public bool Unack { get; set; }
    public List<MonitoringEvent> Events { get; private set; } = [];

    public async Task OnGetAsync() => Events = await admin.MonitoringAsync(Unack);

    public Task<IActionResult> OnPostAckAsync(int id) => Run(async () =>
    {
        await monitoring.AcknowledgeAsync(id, Actor, audit);
        Flash(T["admin.mon.acked"]);
        return RedirectToPage(new { Unack });
    }, OnGetAsync);
}
