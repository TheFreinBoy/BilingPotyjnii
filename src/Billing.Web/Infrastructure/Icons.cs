using Microsoft.AspNetCore.Html;

namespace Billing.Web.Infrastructure;

/// <summary>Власний набір лінійних SVG-іконок 24×24 (без зовнішніх бібліотек і шрифтів).</summary>
public static class Icons
{
    /// <summary>Знак «Білінг Потужний»: дві смуги сигналу переходять у блискавку (заливка currentColor).</summary>
    public static IHtmlContent Logo(string cls = "logo-glyph") => new HtmlString(
        $"<svg class=\"{cls}\" viewBox=\"0 0 64 64\" aria-hidden=\"true\" focusable=\"false\" fill=\"currentColor\">" +
        "<rect x=\"9\" y=\"38\" width=\"8\" height=\"16\" rx=\"3\"/>" +
        "<rect x=\"20\" y=\"28\" width=\"8\" height=\"26\" rx=\"3\"/>" +
        "<path d=\"M46 6 31 35h11l-6 23 20-32H44l6-20z\"/></svg>");

    private static readonly Dictionary<string, string> Paths = new()
    {
        ["home"] = "M3 10.5 12 3l9 7.5V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z",
        ["wallet"] = "M3 7v11a2 2 0 0 0 2 2h15V9H5a2 2 0 0 1-2-2zm0 0a2 2 0 0 1 2-2h12v4M16.5 14.5h.01",
        ["layers"] = "M12 3 2 8l10 5 10-5zM2 12.5l10 5 10-5M2 17l10 5 10-5",
        ["sim"] = "M7 3h7l5 5v12a1 1 0 0 1-1 1H7a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1zM9.5 11.5h5v5h-5z",
        ["gift"] = "M3 9h18v4H3zM5 13v8h14v-8M12 9v12M12 9S10.5 4 8 4a2.5 2.5 0 0 0 0 5M12 9s1.5-5 4-5a2.5 2.5 0 0 1 0 5",
        ["activity"] = "M3 12h4l3 8 4-16 3 8h4",
        ["sparkles"] = "M12 3l1.8 4.7 4.7 1.8-4.7 1.8L12 16l-1.8-4.7-4.7-1.8 4.7-1.8zM19 15l.8 2.2 2.2.8-2.2.8L19 21l-.8-2.2-2.2-.8 2.2-.8z",
        ["bell"] = "M6 9a6 6 0 1 1 12 0c0 6.5 3 8 3 8H3s3-1.5 3-8M10 20.5a2 2 0 0 0 4 0",
        ["chat"] = "M21 12a8.5 8.5 0 0 1-12.3 7.6L3 21l1.5-5.2A8.5 8.5 0 1 1 21 12z",
        ["user"] = "M20 21a8 8 0 0 0-16 0M12 13a5 5 0 1 0 0-10 5 5 0 0 0 0 10z",
        ["dashboard"] = "M3 3h8v10H3zM13 3h8v6h-8zM13 11h8v10h-8zM3 15h8v6H3z",
        ["sliders"] = "M4 6h10M18 6h2M16 4v4M4 12h4M12 12h8M10 10v4M4 18h12M18 16v4",
        ["tag"] = "M3 3h8l10 10-8 8L3 11zM7.5 7.5h.01",
        ["receipt"] = "M5 3h14v18l-3-2-2 2-2-2-2 2-2-2-3 2zM9 8h6M9 12h6M9 16h3",
        ["users"] = "M17 21a6 6 0 0 0-12 0M11 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM21 21a5 5 0 0 0-4-4.9M16 3.1a4 4 0 0 1 0 7.8",
        ["antenna"] = "M12 12v9M8.5 8.5a5 5 0 0 1 7 0M5.6 5.6a9 9 0 0 1 12.8 0M12 12h.01",
        ["chart"] = "M3 21h18M7 17v-6M12 17V7M17 17v-9",
        ["shield"] = "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM9 12l2 2 4-4",
        ["pulse"] = "M3 12h4l2-5 4 10 2-5h6",
        ["search"] = "M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14zM21 21l-4.3-4.3",
        ["inbox"] = "M3 13h5l1 3h6l1-3h5M5.5 5h13L21 13v6a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-6z",
        ["logout"] = "M15 4h4a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1h-4M10 17l-5-5 5-5M5 12h11",
        ["code"] = "M8 6l-6 6 6 6M16 6l6 6-6 6",
        ["message"] = "M4 4h16v12H8l-4 4z",
        ["bolt"] = "M13 2 4 14h7l-1 8 9-12h-7z",
        ["download"] = "M12 3v12M7 10l5 5 5-5M4 20h16",
        ["plus"] = "M12 5v14M5 12h14",
        ["arrow"] = "M5 12h14M13 6l6 6-6 6",
        ["menu"] = "M4 6h16M4 12h16M4 18h16",
        ["card"] = "M2 6a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2zM2 10h20M6 15h4",
        ["swap"] = "M7 4 3 8l4 4M3 8h14M17 20l4-4-4-4M21 16H7",
        ["wifi"] = "M2 9a15 15 0 0 1 20 0M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01",
        ["phone"] = "M5 4h4l2 5-2.5 1.5a11 11 0 0 0 5 5L15 13l5 2v4a2 2 0 0 1-2 2A16 16 0 0 1 3 6a2 2 0 0 1 2-2",
        ["check"] = "M5 12.5l4.5 4.5L19 7.5",
        ["star"] = "M12 3l2.8 5.7 6.2.9-4.5 4.4 1 6.2L12 17.3 6.5 20.2l1-6.2L3 9.6l6.2-.9z",
        ["shieldlock"] = "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM9.5 11.5h5v4h-5zM10.5 11.5V10a1.5 1.5 0 0 1 3 0v1.5",
    };

    public static IHtmlContent Get(string name, string cls = "ico") =>
        new HtmlString($"<svg class=\"{cls}\" viewBox=\"0 0 24 24\" aria-hidden=\"true\" focusable=\"false\"><path d=\"{Paths.GetValueOrDefault(name, Paths["star"])}\"/></svg>");
}
