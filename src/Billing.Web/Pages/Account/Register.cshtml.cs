using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>Реєстрація за номером телефону + SMS-код + пароль (Spec #1, FR 2.1.1).</summary>
public class RegisterModel(AuthService auth, SignInHelper signIn) : AppPage
{
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? Code { get; set; }
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public DateOnly? BirthDate { get; set; }
    public bool CodeSent { get; set; }

    public void OnGet() { }

    public Task<IActionResult> OnPostRequestCodeAsync() => Run(async () =>
    {
        Phone = PhoneNumber.Normalize(Phone);
        await auth.RequestCodeAsync(Phone, OtpPurpose.Register);
        CodeSent = true;
        return Page();
    });

    public Task<IActionResult> OnPostAsync()
    {
        CodeSent = true;
        return Run(async () =>
        {
            var user = await auth.RegisterAsync(Phone ?? "", Code ?? "", Password ?? "", Name ?? "", BirthDate, Text.Culture);
            await signIn.SignInAsync(user);
            Flash(T["auth.register.done"]);
            return Redirect("/Cabinet");
        });
    }
}
