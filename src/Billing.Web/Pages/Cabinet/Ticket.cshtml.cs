using Billing.Core.Common;
using Billing.Core.Support;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Звернення абонента: публічні коментарі та відповідь (FR 4.2.2).</summary>
public class TicketModel(SupportService support) : AppPage
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    [BindProperty] public string? Text { get; set; }
    public Ticket Ticket { get; private set; } = null!;

    private async Task LoadAsync() => Ticket = await support.GetAsync(Id, Actor);

    public async Task<IActionResult> OnGetAsync()
    {
        try { await LoadAsync(); }
        catch (NotFoundException) { return NotFound(); }
        return Page();
    }

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        await support.AddCommentAsync(Id, Text ?? "", false, Actor);
        Flash(T["cabinet.ticket.commented"]);
        return RedirectToPage(new { id = Id });
    }, LoadAsync);
}
