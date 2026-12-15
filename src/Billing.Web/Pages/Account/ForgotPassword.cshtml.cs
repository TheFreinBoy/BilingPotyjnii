using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>
/// Відновлення доступу одноразовим кодом зі строком дії 15 хв (Spec #2, NFR-S-2):
/// код надходить у SMS, якщо введено номер, або листом, якщо введено e-mail.
/// </summary>
public class ForgotPasswordModel(AuthService auth) : AppPage
{
    /// <summary>Номер телефону або e-mail.</summary>
    [BindProperty] public string? Login { get; set; }
    [BindProperty] public string? Code { get; set; }
    [BindProperty] public string? Password { get; set; }
    public bool CodeSent { get; set; }
    public bool ByEmail => AuthService.IsEmail(Login);

    public void OnGet() { }

    public Task<IActionResult> OnPostRequestCodeAsync() => Run(async () =>
    {
        Login = await auth.RequestPasswordResetAsync(Login ?? "");
        CodeSent = true;
        return Page();
    });

    public Task<IActionResult> OnPostAsync()
    {
        CodeSent = true;
        return Run(async () =>
        {
            await auth.ResetPasswordAsync(Login ?? "", Code ?? "", Password ?? "");
            Flash(T["auth.forgot.done"]);
            return RedirectToPage("/Account/Login");
        });
    }
}
