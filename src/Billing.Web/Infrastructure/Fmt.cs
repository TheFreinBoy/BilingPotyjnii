using System.Globalization;

namespace Billing.Web.Infrastructure;

/// <summary>Форматування для відображення. Час зберігається в UTC і показується в часовому поясі Києва.</summary>
public static class Fmt
{
    private static readonly TimeZoneInfo Kyiv = FindKyiv();

    private static TimeZoneInfo FindKyiv()
    {
        foreach (var id in new[] { "Europe/Kyiv", "Europe/Kiev", "FLE Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz)) return tz;
        return TimeZoneInfo.Utc;
    }

    public static System.DateTime Local(System.DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(System.DateTime.SpecifyKind(utc, DateTimeKind.Utc), Kyiv);

    public static string Money(decimal v) => v.ToString("#,0.00", CultureInfo.InvariantCulture).Replace(",", " ") + " ₴";
    public static string Points(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture).Replace(",", " ");
    public static string Date(System.DateTime? utc) => utc is null ? "—" : Local(utc.Value).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    public static string DateTime(System.DateTime? utc) => utc is null ? "—" : Local(utc.Value).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    public static string Iso(System.DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>МБ у зручному вигляді: 1536 → «1.5 ГБ».</summary>
    public static string Data(int mb, bool en = false) => mb >= 1024
        ? (mb / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + (en ? " GB" : " ГБ")
        : mb.ToString(CultureInfo.InvariantCulture) + (en ? " MB" : " МБ");

    public static string Data(int mb) => Data(mb, Text.Culture == "en");

    public static int Percent(int part, int total) => total <= 0 ? 0 : (int)Math.Clamp(Math.Round(part * 100.0 / total), 0, 100);

    public static string Phone(string e164) => e164.Length == 13
        ? $"{e164[..3]} {e164[3..6]} {e164[6..9]} {e164[9..11]} {e164[11..]}"
        : e164;
}
