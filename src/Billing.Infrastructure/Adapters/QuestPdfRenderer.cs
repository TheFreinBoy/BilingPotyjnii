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

    public byte[] Render(ReportTable table, PdfMeta meta) => Build(table, meta).GeneratePdf();

    /// <summary>Растрові зображення сторінок (попередній перегляд і візуальна перевірка кирилиці).</summary>
    public IEnumerable<byte[]> RenderImages(ReportTable table, PdfMeta meta, int dpi = 110) =>
        Build(table, meta).GenerateImages(new ImageGenerationSettings { RasterDpi = dpi, ImageFormat = ImageFormat.Png });

    private static IDocument Build(ReportTable table, PdfMeta meta)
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
                    foreach (var w in ColumnWeights(table, columns)) cd.RelativeColumn(w);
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
        }));
    }

    /// <summary>Ширини колонок пропорційно середній довжині тексту (вибірка перших 200 рядків), у межах 4…40 символів.</summary>
    private static float[] ColumnWeights(ReportTable table, int columns)
    {
        var weights = new float[columns];
        var sample = table.Rows.Take(200).ToList();
        for (var i = 0; i < columns; i++)
        {
            var header = i < table.Columns.Count ? table.Columns[i].Length : 4;
            var avg = sample.Count == 0 ? header
                : sample.Average(r => i < r.Count ? TableExport.FormatCell(r[i]).Length : 0);
            weights[i] = Math.Clamp((float)Math.Max(avg, header * 0.6), 4f, 40f);
        }
        return weights;
    }
}
