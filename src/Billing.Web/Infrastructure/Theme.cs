namespace Billing.Web.Infrastructure;

/// <summary>
/// Тема інтерфейсу (світла/темна). Вибір користувача зберігається в cookie <c>theme</c>,
/// щоб сервер одразу віддав &lt;html data-theme&gt; без «спалаху» світлої теми.
/// Без cookie тему визначає js/theme.js за prefers-color-scheme.
/// </summary>
public static class Theme
{
    public const string Cookie = "theme";

    public static string? FromRequest(HttpContext ctx) =>
        ctx.Request.Cookies.TryGetValue(Cookie, out var v) && v is "dark" or "light" ? v : null;

    /// <summary>Колір рядка стану браузера/PWA для поточної теми.</summary>
    public static string BarColor(HttpContext ctx) => FromRequest(ctx) == "dark" ? "#11131a" : "#c8f03c";
}
