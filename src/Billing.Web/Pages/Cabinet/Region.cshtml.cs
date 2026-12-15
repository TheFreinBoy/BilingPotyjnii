using Billing.Core.Administration;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Збереження регіону абонента з профілю (лише POST; GET повертає на профіль).</summary>
public class RegionModel(AdminService admin) : AppPage
{
    public IActionResult OnGet() => RedirectToPage("/Cabinet/Profile");

    public async Task<IActionResult> OnPostAsync(string? region)
    {
        try
        {
            await admin.SetRegionAsync(UserId, region, Actor);
            Flash(T["region.saved"]);
        }
        catch (Billing.Core.Common.BillingException e)
        {
            Flash(e.Message, "error");
        }
        return RedirectToPage("/Cabinet/Profile");
    }
}
