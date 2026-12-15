using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>
/// Профіль абонента: контактні дані, мова, пароль (FR 2.1.3, Spec #3, #28);
/// підтвердження нового e-mail кодом; вивантаження та видалення персональних даних (NFR-S-3).
/// </summary>
public class ProfileModel(ProfileService profiles, PrivacyService privacy, SignInHelper signIn, TimeProvider clock) : AppPage
{
    public User Me { get; private set; } = null!;
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string Language { get; set; } = "uk";
    [BindProperty] public string? CurrentPassword { get; set; }
    [BindProperty] public string? NewPassword { get; set; }
    /// <summary>Нова адреса, що чекає на код підтвердження.</summary>
    [BindProperty] public string? PendingEmail { get; set; }
    [BindProperty] public string? EmailCode { get; set; }
    [BindProperty] public string? DeletePassword { get; set; }
    [BindProperty] public string? DeleteConfirm { get; set; }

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
        var result = await profiles.UpdateAsync(UserId, Name ?? "", Email, Language);
        CultureCookie.Set(HttpContext, result.User.Language);
        if (result.PendingEmail is null)
        {
            Flash(T["cabinet.profile.saved"]);
            return RedirectToPage();
        }
        // Ім'я та мову збережено; e-mail зміниться після введення коду з листа на нову адресу.
        PendingEmail = result.PendingEmail;
        Email = null;
        await LoadAsync();
        return Page();
    }, LoadAsync);

    public Task<IActionResult> OnPostConfirmEmailAsync() => Run(async () =>
    {
        await profiles.ConfirmEmailChangeAsync(UserId, PendingEmail, EmailCode);
        Flash(T["profile2.emailChanged"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostResendEmailAsync() => Run(async () =>
    {
        PendingEmail = await profiles.RequestEmailChangeAsync(UserId, PendingEmail);
        await LoadAsync();
        return Page();
    }, LoadAsync);

    public Task<IActionResult> OnPostPasswordAsync() => Run(async () =>
    {
        await profiles.ChangePasswordAsync(UserId, CurrentPassword ?? "", NewPassword ?? "");
        Flash(T["cabinet.profile.passwordChanged"]);
        return Redirect("/Account/Login");
    }, LoadAsync);

    /// <summary>Вивантаження власних даних у JSON (право на доступ і перенесення даних).</summary>
    public async Task<IActionResult> OnPostExportAsync()
    {
        var export = await privacy.ExportAsync(UserId);
        var name = $"bilinh-potuzhnyi-my-data-{clock.GetUtcNow():yyyyMMdd-HHmm}.json";
        return File(PrivacyService.ToJson(export), "application/json; charset=utf-8", name);
    }

    /// <summary>Видалення акаунта: анонімізація персональних даних, фінансові записи зберігаються.</summary>
    public Task<IActionResult> OnPostDeleteAsync() => Run(async () =>
    {
        await privacy.DeleteAccountAsync(UserId, DeletePassword, DeleteConfirm);
        await signIn.SignOutAsync();
        Flash(T["profile2.deleted"]);
        return Redirect("/");
    }, LoadAsync);
}
