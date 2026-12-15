using System.Globalization;
using System.Net;
using System.Text;
using Billing.Core.Billing;
using Microsoft.AspNetCore.Html;

namespace Billing.Web.Infrastructure;

/// <summary>
/// Серверний SVG-графік «Витрати за місяцями»: стовпчики з накопиченням (абонплата, пакети,
/// поза пакетом) і лінія поповнень. Без JS і сторонніх бібліотек (CSP script-src 'self').
/// Кольори задаються CSS-класами, тому графік підлаштовується під світлу й темну тему.
/// </summary>
public static class SpendingChart
{
    private const int W = 960, H = 300, L = 64, R = 16, Top = 18, B = 34;

    public static decimal NiceMax(decimal max)
    {
        if (max <= 0) return 100;
        var pow = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)max)));
        foreach (var m in new[] { 1m, 2m, 2.5m, 5m, 10m })
            if (m * pow >= max) return m * pow;
        return 10 * pow;
    }

    public static string MonthLabel(MonthlySpending m, string culture)
    {
        var ci = CultureInfo.GetCultureInfo(culture == "en" ? "en-US" : "uk-UA");
        var name = ci.DateTimeFormat.GetAbbreviatedMonthName(m.Month).TrimEnd('.');
        return m.Month == 1 ? $"{name} {m.Year % 100:D2}" : name;
    }

    public static IHtmlContent Render(IReadOnlyList<MonthlySpending> data, Text t, string id = "spend")
    {
        var culture = Text.Culture;
        var inv = CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.#", inv);
        string E(string s) => WebUtility.HtmlEncode(s);

        var max = NiceMax(data.Count == 0 ? 0 : data.Max(d => Math.Max(d.Total, d.TopUps)));
        var plotW = W - L - R;
        var plotH = H - Top - B;
        var slot = data.Count == 0 ? plotW : (double)plotW / data.Count;
        var barW = Math.Min(44, slot * 0.56);
        double Y(decimal v) => Top + plotH - (double)(v / max) * plotH;

        var total = data.Sum(d => d.Total);
        var avg = data.Count == 0 ? 0 : total / data.Count;
        var peak = data.OrderByDescending(d => d.Total).FirstOrDefault();
        var summary = peak is null || total == 0
            ? t["ui3.chart.empty"]
            : t["ui3.chart.summary", data.Count, Fmt.Money(total), Fmt.Money(Math.Round(avg, 2)), MonthLabel(peak, culture), Fmt.Money(peak.Total)];

        var sb = new StringBuilder();
        sb.Append($"<figure class=\"spend-chart\"><svg viewBox=\"0 0 {W} {H}\" role=\"img\" aria-labelledby=\"{id}-t {id}-d\" preserveAspectRatio=\"xMidYMid meet\">");
        sb.Append($"<title id=\"{id}-t\">{E(t["ui3.chart.title"])}</title><desc id=\"{id}-d\">{E(summary)}</desc>");

        // Сітка та підписи осі Y (₴)
        for (var i = 0; i <= 4; i++)
        {
            var v = max * i / 4;
            var y = Y(v);
            sb.Append($"<line class=\"sc-grid\" x1=\"{L}\" x2=\"{W - R}\" y1=\"{F(y)}\" y2=\"{F(y)}\"/>");
            sb.Append($"<text class=\"sc-axis\" x=\"{L - 8}\" y=\"{F(y + 4)}\" text-anchor=\"end\">{v.ToString("#,0", inv).Replace(",", " ")} ₴</text>");
        }

        var points = new List<string>();
        for (var i = 0; i < data.Count; i++)
        {
            var d = data[i];
            var cx = L + slot * i + slot / 2;
            var x = cx - barW / 2;
            var y0 = (double)Top + plotH;
            sb.Append($"<g class=\"sc-bar\" style=\"--i:{i}\"><title>{E(MonthLabel(d, culture))}: {E(Fmt.Money(d.Total))}</title>");
            foreach (var (cls, val) in new[] { ("sc-sub", d.Subscription), ("sc-addon", d.Addons), ("sc-usage", d.Usage) })
            {
                if (val <= 0) continue;
                var h = (double)(val / max) * plotH;
                y0 -= h;
                sb.Append($"<rect class=\"{cls}\" x=\"{F(x)}\" y=\"{F(y0)}\" width=\"{F(barW)}\" height=\"{F(Math.Max(h, 1))}\" rx=\"3\"/>");
            }
            sb.Append("</g>");
            sb.Append($"<text class=\"sc-axis\" x=\"{F(cx)}\" y=\"{H - 12}\" text-anchor=\"middle\">{E(MonthLabel(d, culture))}</text>");
            points.Add($"{F(cx)},{F(Y(d.TopUps))}");
        }
        if (points.Count > 1)
            sb.Append($"<polyline class=\"sc-topup\" points=\"{string.Join(' ', points)}\"/>");
        foreach (var p in points)
        {
            var xy = p.Split(',');
            sb.Append($"<circle class=\"sc-topup-dot\" cx=\"{xy[0]}\" cy=\"{xy[1]}\" r=\"4\"/>");
        }
        sb.Append($"<line class=\"sc-base\" x1=\"{L}\" x2=\"{W - R}\" y1=\"{Top + plotH}\" y2=\"{Top + plotH}\"/>");
        sb.Append("</svg>");

        // Легенда
        sb.Append("<figcaption class=\"sc-legend\">");
        foreach (var (cls, key) in new[] { ("sc-sub", "ui3.chart.subscription"), ("sc-addon", "ui3.chart.addons"), ("sc-usage", "ui3.chart.usage"), ("sc-topup", "ui3.chart.topups") })
            sb.Append($"<span><i class=\"sw {cls}\" aria-hidden=\"true\"></i>{E(t[key])}</span>");
        sb.Append("</figcaption>");

        // Таблиця для екранних читачів (WCAG 1.1.1)
        sb.Append($"<table class=\"sr-only\"><caption>{E(t["ui3.chart.title"])}</caption><thead><tr>");
        foreach (var key in new[] { "ui3.chart.month", "ui3.chart.subscription", "ui3.chart.addons", "ui3.chart.usage", "ui3.chart.total", "ui3.chart.topups" })
            sb.Append($"<th scope=\"col\">{E(t[key])}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var d in data)
            sb.Append($"<tr><th scope=\"row\">{E(MonthLabel(d, culture))} {d.Year}</th><td>{E(Fmt.Money(d.Subscription))}</td><td>{E(Fmt.Money(d.Addons))}</td><td>{E(Fmt.Money(d.Usage))}</td><td>{E(Fmt.Money(d.Total))}</td><td>{E(Fmt.Money(d.TopUps))}</td></tr>");
        sb.Append("</tbody></table></figure>");
        return new HtmlString(sb.ToString());
    }
}
