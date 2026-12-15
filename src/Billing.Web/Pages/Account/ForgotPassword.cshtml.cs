using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>Відновлення доступу одноразовим кодом зі строком дії 15 хв (Spec #2, NFR-S-2).</summary>
public class ForgotPasswordModel(AuthService auth) : AppPage
{
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? Code { get; set; }
    [BindProperty] public string? Password { get; set; }
    public bool CodeSent { get; set; }

    public void OnGet() { }

    public Task<IActionResult> OnPostRequestCodeAsync() => Run(async () =>
    {
        Phone = PhoneNumber.Normalize(Phone);
        await auth.RequestCodeAsync(Phone, OtpPurpose.ResetPassword);
        CodeSent = true;
        return Page();
    });

    public Task<IActionResult> OnPostAsync()
    {
        CodeSent = true;
        return Run(async () =>
        {
            await auth.ResetPasswordAsync(Phone ?? "", Code ?? "", Password ?? "");
            Flash(T["auth.forgot.done"]);
            return RedirectToPage("/Account/Login");
        });
    }
}
