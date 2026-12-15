using Billing.Core.Accounts;
using Billing.Core.Support;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Support;

/// <summary>Тікет: коментарі, взяття в роботу, зміна статусу, ескалація (FR 4.2.2–4.2.5).</summary>
public class TicketModel(SupportService support, BillingDbContext db) : AppPage
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public bool Internal { get; set; }
    [BindProperty] public TicketStatus NewStatus { get; set; } = TicketStatus.Resolved;
    [BindProperty] public string? Resolution { get; set; }
    [BindProperty] public string? Reason { get; set; }

    public Ticket Ticket { get; private set; } = null!;
    public User? Subscriber { get; private set; }
    public string? AssigneeName { get; private set; }

    private async Task LoadAsync()
    {
        Ticket = await support.GetAsync(Id, Actor);
        Subscriber = await db.Users.FirstOrDefaultAsync(u => u.Id == Ticket.SubscriberId);
        AssigneeName = Ticket.AssigneeId is null ? null : await db.Users.Where(u => u.Id == Ticket.AssigneeId).Select(u => u.Name).FirstOrDefaultAsync();
    }

    public Task<IActionResult> OnGetAsync() => Run(async () => { await LoadAsync(); return Page(); });

    private IActionResult Back() => Redirect($"/Support/Ticket?id={Id}");

    public Task<IActionResult> OnPostCommentAsync() => Run(async () =>
    {
        await support.AddCommentAsync(Id, Text ?? "", Internal, Actor);
        Flash(T["support.ticket.commented"]);
        return Back();
    }, LoadAsync);

    public Task<IActionResult> OnPostTakeAsync() => Run(async () =>
    {
        await support.TakeAsync(Id, Actor);
        Flash(T["support.ticket.taken"]);
        return Back();
    }, LoadAsync);

    public Task<IActionResult> OnPostStatusAsync() => Run(async () =>
    {
        await support.ChangeStatusAsync(Id, NewStatus, Resolution, Actor);
        Flash(T["support.ticket.statusChanged", T.Enum(NewStatus)]);
        return Back();
    }, LoadAsync);

    public Task<IActionResult> OnPostEscalateAsync() => Run(async () =>
    {
        await support.EscalateAsync(Id, Reason ?? "", Actor);
        Flash(T["support.ticket.escalated"], "warning");
        return Back();
    }, LoadAsync);
}
