using System.Globalization;
using Billing.Core.Common;

namespace Billing.Web.Pages.Admin;

/// <summary>
/// Розбір десяткових значень форм незалежно від культури інтерфейсу: браузер надсилає
/// input[type=number] з крапкою, а стандартний binder для «uk» очікує кому.
/// </summary>
public static class StaffInput
{
    public static decimal Dec(string? s, string field)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0m;
        if (decimal.TryParse(s.Trim().Replace(" ", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return v;
        throw new ValidationException(ErrorCodes.InvalidAmount, $"Некоректне число в полі «{field}».");
    }

    public static string Str(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);
}

/// <summary>Переведення дат, введених у формах (київський час), у UTC для запитів до БД.</summary>
public static class StaffDates
{
    private static readonly TimeZoneInfo Kyiv = Find();

    private static TimeZoneInfo Find()
    {
        foreach (var id in new[] { "Europe/Kyiv", "Europe/Kiev", "FLE Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz)) return tz;
        return TimeZoneInfo.Utc;
    }

    public static DateTime ToUtc(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified), Kyiv);
}
