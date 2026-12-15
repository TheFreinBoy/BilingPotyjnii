using Billing.Core.Administration;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Журнал аудиту дій персоналу з фільтрами та пагінацією (FR 1.3.3).</summary>
public class AuditModel(AdminService admin) : AppPage
{
    [BindProperty(SupportsGet = true)] public DateTime? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateTime? To { get; set; }
    [BindProperty(SupportsGet = true)] public string? ActorName { get; set; }
    [BindProperty(SupportsGet = true)] public string? Action { get; set; }
    [BindProperty(SupportsGet = true)] public int P { get; set; } = 1;
    public List<AuditEntry> Items { get; private set; } = [];
    public int Total { get; private set; }
    public List<string> Actions { get; private set; } = [];
    public int Pages => Math.Max(1, (Total + 49) / 50);

    public async Task OnGetAsync()
    {
        if (P < 1) P = 1;
        var (items, total) = await admin.AuditAsync(new AuditFilter(
            From is null ? null : StaffDates.ToUtc(From.Value), To is null ? null : StaffDates.ToUtc(To.Value.AddDays(1)),
            ActorName, string.IsNullOrEmpty(Action) ? null : Action, P));
        Items = items; Total = total;
        Actions = await admin.AuditActionsAsync();
    }

    public string PageUrl(int p) =>
        $"?From={From:yyyy-MM-dd}&To={To:yyyy-MM-dd}&ActorName={Uri.EscapeDataString(ActorName ?? "")}&Action={Uri.EscapeDataString(Action ?? "")}&P={p}";
}
