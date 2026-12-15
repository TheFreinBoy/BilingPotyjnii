using Billing.Core.Support;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Звернення абонента до підтримки з підказками FAQ (рис. 3.3.4, FR 4.2.1).</summary>
public class TicketsModel(SupportService support) : AppPage
{
    [BindProperty(SupportsGet = true)] public TicketType Type { get; set; } = TicketType.Billing;
    [BindProperty] public string? Subject { get; set; }
    [BindProperty] public string? Description { get; set; }
    public List<Ticket> Items { get; private set; } = [];
    public IReadOnlyList<FaqItem> Faq => SupportService.Faq(Type);

    private async Task LoadAsync() => Items = await support.ListAsync(subscriberId: UserId);

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        var t = await support.CreateTicketAsync(UserId, Type, Subject ?? "", Description ?? "", Actor);
        Flash(T["cabinet.tickets.created", t.Id]);
        return Redirect($"/Cabinet/Ticket?id={t.Id}");
    }, LoadAsync);

    public static string Badge(TicketStatus s) => s switch
    {
        TicketStatus.New => "badge-info",
        TicketStatus.InProgress => "badge-primary",
        TicketStatus.Escalated => "badge-warning",
        TicketStatus.Resolved => "badge-success",
        _ => "badge-muted",
    };
}
