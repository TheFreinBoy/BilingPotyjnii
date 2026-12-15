using Billing.Core.Administration;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Billing.Infrastructure.Adapters;

/// <summary>
/// PDF через QuestPDF (Community License). Шрифт Lato входить у пакет QuestPDF і містить кирилицю,
/// тому документ однаково виглядає на Windows, Linux і macOS без системних шрифтів.
/// </summary>
public sealed class QuestPdfRenderer : IPdfRenderer
{
    private const string Ink = "#14161F";
    private const string Lime = "#C8F03C";
    private const string Paper = "#FBF8F1";

    static QuestPdfRenderer()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseEnvironmentFonts = false;
    }

    public byte[] Render(ReportTable table, PdfMeta meta)
    {
        var columns = table.Columns.Count == 0 ? 1 : table.Columns.Count;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(28);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(s => s.FontFamily(Fonts.Lato).FontSize(9).FontColor(Ink));

            page.Header().PaddingBottom(10).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(meta.Title).FontSize(17).Bold();
                    if (!string.IsNullOrWhiteSpace(meta.Subtitle))
                        c.Item().Text(meta.Subtitle).FontSize(10).FontColor(Colors.Grey.Darken2);
                });
                row.ConstantItem(170).AlignRight().AlignMiddle().Background(Lime).Border(1.2f).BorderColor(Ink)
                    .PaddingVertical(4).PaddingHorizontal(8)
                    .Text($"{meta.GeneratedLabel}: {meta.GeneratedAtLocal:dd.MM.yyyy HH:mm}").FontSize(8).Bold();
            });

            page.Content().Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    for (var i = 0; i < columns; i++) cd.RelativeColumn();
                });
                t.Header(h =>
                {
                    foreach (var col in table.Columns)
                        h.Cell().Background(Ink).PaddingVertical(5).PaddingHorizontal(4)
                            .Text(col).FontColor(Lime).Bold().FontSize(8.5f);
                });
                var even = false;
                foreach (var row in table.Rows)
                {
                    var bg = even ? Paper : "#FFFFFF";
                    for (var i = 0; i < columns; i++)
                    {
                        var value = i < row.Count ? row[i] : null;
                        var cell = t.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
                            .PaddingVertical(3).PaddingHorizontal(4);
                        var text = TableExport.FormatCell(value);
                        if (value is decimal or int or long or double) cell.AlignRight().Text(text);
                        else cell.Text(text);
                    }
                    even = !even;
                }
            });

            page.Footer().AlignCenter().Text(x =>
            {
                x.Span($"{meta.PageLabel} ").FontSize(8);
                x.CurrentPageNumber().FontSize(8);
                x.Span(" / ").FontSize(8);
                x.TotalPages().FontSize(8);
            });
        })).GeneratePdf();
    }
}
