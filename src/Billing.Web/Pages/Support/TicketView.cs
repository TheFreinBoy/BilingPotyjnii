using Billing.Core.Support;

namespace Billing.Web.Pages.Support;

public static class TicketView
{
    public static string StatusClass(TicketStatus s) => s switch
    {
        TicketStatus.New => "badge-info",
        TicketStatus.InProgress => "badge-primary",
        TicketStatus.Escalated => "badge-danger",
        TicketStatus.Resolved => "badge-success",
        _ => "badge-muted",
    };
}
