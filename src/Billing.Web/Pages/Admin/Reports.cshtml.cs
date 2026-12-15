using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Звіти з експортом у CSV / XLSX (Spec #18, FR 1.3.2); кожен експорт пишеться в аудит.</summary>
public class ReportsModel(AdminService admin, IBillingDb db, TimeProvider clock) : AppPage
{
    [BindProperty(SupportsGet = true)] public ReportType Type { get; set; } = ReportType.Revenue;
    [BindProperty(SupportsGet = true)] public DateTime? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateTime? To { get; set; }
    public ReportTable? Table { get; private set; }

    private (DateTime from, DateTime to) Range()
    {
        var today = Fmt.Local(clock.Now()).Date;
        From ??= today.AddDays(-30);
        To ??= today;
        // Межі введено в київському часі; "по" включно.
        return (StaffDates.ToUtc(From.Value), StaffDates.ToUtc(To.Value.AddDays(1)));
    }

    public Task<IActionResult> OnGetAsync() => Run(async () =>
    {
        var (f, t) = Range();
        Table = await admin.BuildReportAsync(Type, f, t);
        return Page();
    });

    public Task<IActionResult> OnGetExportAsync(string format) => Run(async () =>
    {
        var (f, t) = Range();
        var table = await admin.BuildReportAsync(Type, f, t);
        var xlsx = string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase);
        admin.RecordExport(Actor, Type, xlsx ? "xlsx" : "csv", f, t);
        await db.SaveChangesAsync();
        var name = $"report-{Type.ToString().ToLowerInvariant()}-{From:yyyyMMdd}-{To:yyyyMMdd}";
        return xlsx
            ? File(TableExport.ToXlsx(table), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx")
            : File(TableExport.ToCsv(table), "text/csv; charset=utf-8", name + ".csv");
    });
}
