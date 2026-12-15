using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages;

public class IndexModel : AppPage
{
    public IActionResult OnGet() =>
        User.Role() is { } role ? Redirect(SignInHelper.HomeFor(role)) : Redirect("/Account/Login");
}
