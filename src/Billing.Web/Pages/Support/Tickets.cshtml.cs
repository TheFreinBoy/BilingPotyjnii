using Billing.Core.Support;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Support;

/// <summary>Черга звернень з фільтрами (FR 4.2.x).</summary>
public class TicketsModel(SupportService support, BillingDbContext db) : AppPage
{
    [BindProperty(SupportsGet = true)] public TicketStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public int? Level { get; set; }
    [BindProperty(SupportsGet = true)] public bool Open { get; set; } = true;
    public List<Ticket> Tickets { get; private set; } = [];
    public Dictionary<int, string> Names { get; private set; } = [];

    public async Task OnGetAsync()
    {
        if (Request.Query.ContainsKey("filtered") && !Request.Query.ContainsKey("Open")) Open = false;
        Tickets = await support.ListAsync(Status, Level, null, Open && Status is null);
        var ids = Tickets.Select(t => t.SubscriberId).Concat(Tickets.Where(t => t.AssigneeId != null).Select(t => t.AssigneeId!.Value)).Distinct().ToList();
        Names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name);
    }
}
