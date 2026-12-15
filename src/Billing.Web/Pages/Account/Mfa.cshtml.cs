using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>Другий фактор (SMS-код) для адміністратора та оператора підтримки (NFR-S-5).</summary>
public class MfaModel(AuthService auth, SignInHelper signIn) : AppPage
{
    [BindProperty] public string? Code { get; set; }

    public IActionResult OnGet() => signIn.PendingMfaUser() is null ? RedirectToPage("/Account/Login") : Page();

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        if (signIn.PendingMfaUser() is not { } userId) return RedirectToPage("/Account/Login");
        var user = await auth.CompleteStaffMfaAsync(userId, Code ?? "");
        await signIn.SignInAsync(user);
        return Redirect(SignInHelper.HomeFor(user.Role));
    });
}
