using Billing.Core.Accounts;
using Billing.Core.Common;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Account;

/// <summary>Вхід за паролем або одноразовим SMS-кодом (US1 · FR 2.1.1).</summary>
public class LoginModel(AuthService auth, SignInHelper signIn) : AppPage
{
    [BindProperty(SupportsGet = true)] public string Mode { get; set; } = "password";
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string? Code { get; set; }
    public bool CodeSent { get; set; }

    public IActionResult OnGet() =>
        User.Role() is { } role ? Redirect(SignInHelper.HomeFor(role)) : Page();

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        var user = await auth.LoginWithPasswordAsync(Phone ?? "", Password ?? "");
        if (user.Role != UserRole.Subscriber)
        {
            await auth.RequestCodeAsync(user.Phone, OtpPurpose.StaffMfa);
            signIn.BeginMfa(user.Id);
            return RedirectToPage("/Account/Mfa");
        }
        await signIn.SignInAsync(user);
        return Redirect(SignInHelper.HomeFor(user.Role));
    });

    public Task<IActionResult> OnPostRequestCodeAsync()
    {
        Mode = "code";
        return Run(async () =>
        {
            Phone = PhoneNumber.Normalize(Phone);
            await auth.RequestCodeAsync(Phone, OtpPurpose.Login);
            CodeSent = true;
            return Page();
        });
    }

    public Task<IActionResult> OnPostCodeAsync()
    {
        Mode = "code";
        CodeSent = true;
        return Run(async () =>
        {
            var user = await auth.LoginWithCodeAsync(Phone ?? "", Code ?? "");
            if (user.Role != UserRole.Subscriber)
                throw new BillingException(ErrorCodes.InvalidCredentials, "Працівники оператора входять за паролем і SMS-кодом.");
            await signIn.SignInAsync(user);
            return Redirect("/Cabinet");
        });
    }
}
