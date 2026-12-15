using System.Security.Claims;
using Billing.Core.Accounts;
using Billing.Core.Common;
using Billing.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Infrastructure;

public static class Policies
{
    public const string Subscriber = "Subscriber";
    public const string Staff = "Staff";
    public const string Admin = "Admin";
}

public static class ClaimsExtensions
{
    public const string StampClaim = "billing:stamp";
    public const string PhoneClaim = "billing:phone";

    public static int UserId(this ClaimsPrincipal p) => int.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static int? UserIdOrNull(this ClaimsPrincipal p) => int.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    public static string Phone(this ClaimsPrincipal p) => p.FindFirstValue(PhoneClaim) ?? "";
    public static UserRole? Role(this ClaimsPrincipal p) => Enum.TryParse<UserRole>(p.FindFirstValue(ClaimTypes.Role), out var r) ? r : null;

    public static Actor Actor(this ClaimsPrincipal p) =>
        new(p.UserIdOrNull(), $"{p.Identity?.Name} ({p.Phone()})", p.Role());
}

/// <summary>Вхід/вихід через cookie та тимчасовий маркер очікування другого фактора.</summary>
public sealed class SignInHelper(IHttpContextAccessor http, IDataProtectionProvider dp, TimeProvider clock)
{
    private const string MfaCookie = "billing.mfa";
    private readonly IDataProtector _mfa = dp.CreateProtector("billing.mfa.v1");

    public async Task SignInAsync(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(ClaimsExtensions.PhoneClaim, user.Phone),
            new(ClaimsExtensions.StampClaim, user.SecurityStamp),
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        var ctx = http.HttpContext!;
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = true });
        CultureCookie.Set(ctx, user.Language);
        ctx.Response.Cookies.Delete(MfaCookie);
    }

    public Task SignOutAsync() => http.HttpContext!.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

    /// <summary>Пароль перевірено, очікується SMS-код (працівники оператора, NFR-S-5).</summary>
    public void BeginMfa(int userId)
    {
        var payload = $"{userId}|{clock.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds()}";
        http.HttpContext!.Response.Cookies.Append(MfaCookie, _mfa.Protect(payload),
            new CookieOptions { HttpOnly = true, Secure = http.HttpContext.Request.IsHttps, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromMinutes(10) });
    }

    public int? PendingMfaUser()
    {
        var raw = http.HttpContext!.Request.Cookies[MfaCookie];
        if (raw is null) return null;
        try
        {
            var parts = _mfa.Unprotect(raw).Split('|');
            return long.Parse(parts[1]) > clock.GetUtcNow().ToUnixTimeSeconds() ? int.Parse(parts[0]) : null;
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    public static string HomeFor(UserRole role) => role switch
    {
        UserRole.Admin => "/Admin",
        UserRole.Support => "/Support",
        _ => "/Cabinet",
    };
}

/// <summary>
/// Перевірка штампу безпеки при кожному запиті: після виходу, зміни пароля чи блокування
/// всі раніше видані cookie стають недійсними (завершення сесії на сервері, NFR-S-1).
/// </summary>
public sealed class SecurityStampValidator : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var id = context.Principal?.UserIdOrNull();
        var stamp = context.Principal?.FindFirstValue(ClaimsExtensions.StampClaim);
        if (id is null || stamp is null) { context.RejectPrincipal(); return; }
        var db = context.HttpContext.RequestServices.GetRequiredService<BillingDbContext>();
        var current = await db.Users.Where(u => u.Id == id).Select(u => new { u.SecurityStamp, u.IsBlocked }).FirstOrDefaultAsync();
        if (current is null || current.IsBlocked || current.SecurityStamp != stamp)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        if (context.Request.Path.StartsWithSegments("/api")) { context.Response.StatusCode = 401; return Task.CompletedTask; }
        return base.RedirectToLogin(context);
    }

    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        if (context.Request.Path.StartsWithSegments("/api")) { context.Response.StatusCode = 403; return Task.CompletedTask; }
        return base.RedirectToAccessDenied(context);
    }
}

public static class CultureCookie
{
    public static void Set(HttpContext ctx, string culture)
    {
        if (!Text.Cultures.Contains(culture)) culture = Text.DefaultCulture;
        ctx.Response.Cookies.Append(Microsoft.AspNetCore.Localization.CookieRequestCultureProvider.DefaultCookieName,
            Microsoft.AspNetCore.Localization.CookieRequestCultureProvider.MakeCookieValue(new(culture)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax });
    }
}
