using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Web.Infrastructure;

namespace Billing.Web.Pages.Admin;

/// <summary>Адмін-дашборд: показники агрегуються з БД (FR 1.3.1, Spec #19).</summary>
public class IndexModel(AdminService admin, TimeProvider clock) : AppPage
{
    public int Days { get; private set; } = 30;
    public AdminDashboard Data { get; private set; } = null!;

    public async Task OnGetAsync(int days = 30)
    {
        Days = days is 7 or 30 or 90 ? days : 30;
        var to = clock.Now().Date.AddDays(1);
        Data = await admin.DashboardAsync(to.AddDays(-Days), to);
    }
}
