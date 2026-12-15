using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Core.Payments;
using Billing.Core.Support;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Support;

/// <summary>Картка абонента для підтримки: лише whitelisted-поля (FR 4.1.2–4.1.5).</summary>
public class SubscriberModel(SupportService support) : AppPage
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = "overview";
    public SubscriberCard Card { get; private set; } = null!;

    [BindProperty] public TicketType NewType { get; set; } = TicketType.Billing;
    [BindProperty] public string? NewSubject { get; set; }
    [BindProperty] public string? NewDescription { get; set; }

    public int PendingInvoices => Card.Invoices.Count(i => i.Status == InvoiceStatus.Pending);

    private async Task LoadAsync() => Card = await support.GetCardAsync(Id, Actor);

    public async Task<IActionResult> OnGetAsync()
    {
        try { await LoadAsync(); }
        catch (Billing.Core.Common.NotFoundException) { return NotFound(); }
        return Page();
    }

    public Task<IActionResult> OnPostTicketAsync() => Run(async () =>
    {
        var t = await support.CreateTicketAsync(Id, NewType, NewSubject ?? "", NewDescription ?? "", Actor);
        Flash(T["support.ticket.created", t.Id]);
        return Redirect($"/Support/Ticket?id={t.Id}");
    }, async () => { Tab = "tickets"; await LoadAsync(); });

    /// <summary>CSV для внутрішнього аналізу (FR 4.1.5).</summary>
    public async Task<IActionResult> OnGetCsvAsync()
    {
        await LoadAsync();
        var c = Card;
        var rows = new List<IReadOnlyList<object?>>
        {
            new object?[] { "profile", "phone", c.Phone, null, null },
            new object?[] { "profile", "name", c.Name, null, null },
            new object?[] { "profile", "category", c.Category.ToString(), null, null },
            new object?[] { "profile", "balance", c.Balance, null, null },
            new object?[] { "profile", "bonus", c.BonusBalance, null, null },
            new object?[] { "profile", "tariff", c.TariffName, c.TariffEndAt, null },
            new object?[] { "remaining", "data_mb", c.Remaining.DataMb, null, null },
            new object?[] { "remaining", "minutes", c.Remaining.Minutes, null, null },
            new object?[] { "remaining", "sms", c.Remaining.Sms, null, null },
        };
        rows.AddRange(c.Payments.Select(p => (IReadOnlyList<object?>)new object?[] { "transaction", p.Type.ToString(), p.Amount, p.CreatedAt, p.Description }));
        rows.AddRange(c.Usage.Select(u => (IReadOnlyList<object?>)new object?[] { "usage", u.Kind.ToString(), u.Amount, u.OccurredAt, u.Details }));
        rows.AddRange(c.Tickets.Select(t => (IReadOnlyList<object?>)new object?[] { "ticket", t.Status.ToString(), t.Id, t.CreatedAt, t.Subject }));
        var table = new ReportTable($"Subscriber {c.Phone}", ["section", "key", "value", "time_utc", "details"], rows);
        return File(TableExport.ToCsv(table), "text/csv; charset=utf-8", $"subscriber-{c.Id}.csv");
    }

    /// <summary>PDF-версія картки (NFR-P-3, Spec #25): ті самі whitelisted-поля, мовою інтерфейсу.</summary>
    public async Task<IActionResult> OnGetPdfAsync([FromServices] IPdfRenderer pdf, [FromServices] TimeProvider clock)
    {
        try { await LoadAsync(); }
        catch (Billing.Core.Common.NotFoundException) { return NotFound(); }
        var c = Card;
        string S(string key) => T["staff2.card.section." + key];
        var rows = new List<IReadOnlyList<object?>>
        {
            Row(S("profile"), T["staff2.card.phone"], Fmt.Phone(c.Phone)),
            Row(S("profile"), T["staff2.card.category"], T.Enum(c.Category)),
            Row(S("profile"), T["support.col.balance"], Fmt.Money(c.Balance)),
            Row(S("profile"), T["support.bonus"], Fmt.Points(c.BonusBalance)),
            Row(S("profile"), T["support.col.tariff"], c.TariffName ?? "—", c.TariffEndAt is null ? null : $"{T["support.until"]} {Fmt.Date(c.TariffEndAt)}"),
            Row(S("remaining"), T["staff2.card.data"], Fmt.Data(c.Remaining.DataMb)),
            Row(S("remaining"), T["staff2.card.minutes"], c.Remaining.Minutes),
            Row(S("remaining"), "SMS", c.Remaining.Sms),
        };
        rows.AddRange(c.Payments.Select(p => Row(S("payments"), T.Enum(p.Type), Fmt.Money(p.Amount), Fmt.DateTime(p.CreatedAt), p.Description)));
        rows.AddRange(c.Usage.Select(u => Row(S("usage"), T.Enum(u.Kind), u.Amount, Fmt.DateTime(u.OccurredAt), u.Details)));
        rows.AddRange(c.Tickets.Select(t => Row(S("tickets"), T.Enum(t.Status), $"№{t.Id}", Fmt.DateTime(t.CreatedAt), t.Subject)));
        var table = new ReportTable(c.Name,
            [T["staff2.card.col.section"], T["staff2.card.col.key"], T["staff2.card.col.value"], T["staff2.card.col.time"], T["staff2.card.col.details"]], rows);
        var now = Fmt.Local(clock.Now());
        var bytes = pdf.Render(table, new PdfMeta(T["staff2.card.title", c.Name], Fmt.Phone(c.Phone), now, T["staff2.pdf.generated"], T["staff2.pdf.page"]));
        return File(bytes, "application/pdf", $"subscriber-{c.Id}-{now:yyyyMMdd}.pdf");
    }

    private static IReadOnlyList<object?> Row(string section, string key, object? value, string? time = null, string? details = null) =>
        [section, key, value, time, details];
}
