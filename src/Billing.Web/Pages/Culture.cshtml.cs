using Billing.Core.Accounts;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages;

/// <summary>Перемикання мови інтерфейсу; для авторизованого користувача зберігається в профілі.</summary>
public class CultureModel(ProfileService profiles) : AppPage
{
    public async Task<IActionResult> OnPostAsync(string culture, string? returnUrl)
    {
        if (!Text.Cultures.Contains(culture)) culture = Text.DefaultCulture;
        CultureCookie.Set(HttpContext, culture);
        if (User.UserIdOrNull() is { } id)
        {
            var user = await profiles.GetAsync(id);
            if (user.Language != culture) await profiles.UpdateAsync(id, user.Name, user.Email, culture);
        }
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/");
    }

    public IActionResult OnGet() => Redirect("/");
}
