using Billing.Core.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Billing.Web.Infrastructure;

/// <summary>Базова сторінка: локалізація, поточний користувач, flash-повідомлення, обробка бізнес-помилок.</summary>
public abstract class AppPage : PageModel
{
    protected Text T => HttpContext.RequestServices.GetRequiredService<Text>();
    protected int UserId => User.UserId();
    protected Actor Actor => User.Actor();

    /// <summary>Повідомлення, що показується після переадресації (PRG). kind: success | error | info | warning.</summary>
    protected void Flash(string message, string kind = "success") => TempData["flash"] = $"{kind}|{message}";

    /// <summary>
    /// Виконує дію; бізнес-помилка показується над формою, а сторінка перезавантажує дані через <paramref name="reload"/>.
    /// </summary>
    protected async Task<IActionResult> Run(Func<Task<IActionResult>> action, Func<Task>? reload = null)
    {
        try
        {
            return await action();
        }
        catch (BillingException e)
        {
            ModelState.AddModelError(string.Empty, T.Error(e));
            if (reload is not null) await reload();
            return Page();
        }
    }

    /// <summary>Нова ключ ідемпотентності для форми (повторне надсилання тієї самої форми не дублює операцію).</summary>
    public static string NewIdemKey() => Guid.NewGuid().ToString("N");
}
