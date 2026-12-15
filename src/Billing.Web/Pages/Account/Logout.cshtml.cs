using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>Вихід: сесія завершується на сервері зміною штампу безпеки (NFR-S-1).</summary>
public class LogoutModel(AuthService auth, SignInHelper signIn) : AppPage
{
    public IActionResult OnGet() => Redirect("/");

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.UserIdOrNull() is { } id) await auth.LogoutAsync(id);
        await signIn.SignOutAsync();
        return RedirectToPage("/Account/Login");
    }
}
