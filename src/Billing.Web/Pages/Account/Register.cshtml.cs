using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>
/// Реєстрація (Spec #1, FR 2.1.1): за номером телефону з SMS-кодом або за e-mail з кодом у листі + кодом у SMS.
/// В обох варіантах номер телефону обов'язковий — він є ідентифікатором абонента в білінгу.
/// </summary>
public class RegisterModel(AuthService auth, SignInHelper signIn) : AppPage
{
    [BindProperty(SupportsGet = true)] public string Via { get; set; } = "phone";
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? Code { get; set; }
    /// <summary>Код із SMS — у варіанті з e-mail підтверджує, що номер належить абоненту.</summary>
    [BindProperty] public string? SmsCode { get; set; }
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public DateOnly? BirthDate { get; set; }
    public bool CodeSent { get; set; }
    public bool ByEmail => Via == "email";

    public void OnGet() => Via = Via == "email" ? "email" : "phone";

    public Task<IActionResult> OnPostRequestCodeAsync() => Run(async () =>
    {
        if (ByEmail)
            (Email, Phone) = await auth.RequestEmailRegistrationCodeAsync(Email ?? "", Phone ?? "");
        else
        {
            Phone = PhoneNumber.Normalize(Phone);
            await auth.RequestCodeAsync(Phone, OtpPurpose.Register);
        }
        CodeSent = true;
        return Page();
    });

    public Task<IActionResult> OnPostCompleteAsync()
    {
        CodeSent = true;
        return Run(async () =>
        {
            var user = ByEmail
                ? await auth.RegisterWithEmailAsync(Email ?? "", Phone ?? "", Code ?? "", SmsCode ?? "", Password ?? "", Name ?? "", BirthDate, Text.Culture)
                : await auth.RegisterAsync(Phone ?? "", Code ?? "", Password ?? "", Name ?? "", BirthDate, Text.Culture);
            await signIn.SignInAsync(user);
            Flash(T["auth.register.done"]);
            return Redirect("/Cabinet");
        });
    }
}
