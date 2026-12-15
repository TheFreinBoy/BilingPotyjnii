using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Профіль абонента: контактні дані, мова, пароль (FR 2.1.3, Spec #3, #28).</summary>
public class ProfileModel(ProfileService profiles) : AppPage
{
    public User Me { get; private set; } = null!;
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string Language { get; set; } = "uk";
    [BindProperty] public string? CurrentPassword { get; set; }
    [BindProperty] public string? NewPassword { get; set; }

    private async Task LoadAsync()
    {
        Me = await profiles.GetAsync(UserId);
        Name ??= Me.Name;
        Email ??= Me.Email;
    }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        Language = Me.Language;
    }

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        var user = await profiles.UpdateAsync(UserId, Name ?? "", Email, Language);
        CultureCookie.Set(HttpContext, user.Language);
        Flash(T["cabinet.profile.saved"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostPasswordAsync() => Run(async () =>
    {
        await profiles.ChangePasswordAsync(UserId, CurrentPassword ?? "", NewPassword ?? "");
        Flash(T["cabinet.profile.passwordChanged"]);
        return Redirect("/Account/Login");
    }, LoadAsync);
}
