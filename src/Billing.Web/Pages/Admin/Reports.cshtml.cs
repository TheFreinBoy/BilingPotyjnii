using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Звіти з експортом у CSV / XLSX / PDF (Spec #18, FR 1.3.2); кожен експорт пишеться в аудит.</summary>
public class ReportsModel(AdminService admin, IBillingDb db, TimeProvider clock, IPdfRenderer pdf) : AppPage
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
        var fmt = (format ?? "csv").ToLowerInvariant() switch { "xlsx" => "xlsx", "pdf" => "pdf", _ => "csv" };
        admin.RecordExport(Actor, Type, fmt, f, t);
        await db.SaveChangesAsync();
        var type = Type.ToString().ToLowerInvariant();
        var name = $"report-{type}-{From:yyyyMMdd}-{To:yyyyMMdd}";
        var now = Fmt.Local(clock.Now());
        return fmt switch
        {
            "xlsx" => File(TableExport.ToXlsx(table), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx"),
            "pdf" => File(pdf.Render(table, new PdfMeta(
                    T.Enum(Type),
                    T["staff2.pdf.period", Fmt.Date(f), Fmt.Date(t.AddDays(-1))] + " · " + T["admin.reports.rows", table.Rows.Count],
                    now, T["staff2.pdf.generated"], T["staff2.pdf.page"])),
                "application/pdf", $"report-{type}-{now:yyyyMMdd}.pdf"),
            _ => File(TableExport.ToCsv(table), "text/csv; charset=utf-8", name + ".csv"),
        };
    });
}
