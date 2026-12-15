using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Billing.Core.Administration;
using Billing.Infrastructure.Adapters;

namespace Billing.Tests.Unit;

/// <summary>PDF-звіти (NFR-P-3): документ формується, має сторінки й коректно ламається на кілька сторінок.</summary>
public sealed class PdfRendererTests
{
    private static readonly PdfMeta Meta = new("Доходи за днями", "Період: 01.12.2026 — 15.12.2026", new DateTime(2026, 12, 15, 10, 30, 0));
    private readonly QuestPdfRenderer _renderer = new();

    private static ReportTable Table(int rows) => new("Доходи", ["Дата", "Канал", "Сума, ₴", "Опис"],
        Enumerable.Range(1, rows).Select(i => (IReadOnlyList<object?>)new object?[]
            { new DateOnly(2026, 12, 1).AddDays(i % 28), "Банківська картка", 100.5m + i, $"Поповнення рахунку абонента №{i} — їжак, ґанок, Євген" }).ToList());

    private static int PageCount(byte[] pdf) =>
        Regex.Matches(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page(?!s)").Count;

    [Fact]
    public void Render_CyrillicTable_ReturnsPdfWithPages()
    {
        // Arrange
        var table = Table(10);

        // Act
        var pdf = _renderer.Render(table, Meta);

        // Assert
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.True(PageCount(pdf) > 0);
        var dir = Environment.GetEnvironmentVariable("PDF_SAMPLE_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            File.WriteAllBytes(Path.Combine(dir, "sample-report.pdf"), pdf);
            File.WriteAllBytes(Path.Combine(dir, "sample-report-p1.png"), _renderer.RenderImages(table, Meta).First());
        }
    }


    [Fact]
    public void Render_CyrillicAndSymbols_AllGlyphsAvailableInBundledFont()
    {
        var previous = QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable;
        QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = true; // кидає виняток, якщо у шрифті немає гліфа («тофу»)
        try
        {
            var ex = Record.Exception(() => _renderer.Render(Table(5), Meta));
            Assert.Null(ex);
        }
        finally { QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = previous; }
    }
    [Fact]
    public void Render_ManyRows_SplitsIntoSeveralPages()
    {
        var pdf = _renderer.Render(Table(300), Meta);

        Assert.True(PageCount(pdf) > 1);
    }

    [Fact]
    public void Render_EmptyTable_StillProducesOnePage()
    {
        var pdf = _renderer.Render(new ReportTable("Порожньо", ["A", "B"], []), Meta with { Subtitle = null });

        Assert.Equal(1, PageCount(pdf));
    }

    /// <summary>Замір для README «Звіти»: запускається лише з PDF_BENCH=1, щоб не гальмувати CI.</summary>
    [Fact]
    public void Render_20kRows_Timing()
    {
        if (Environment.GetEnvironmentVariable("PDF_BENCH") != "1") return;
        _renderer.Render(Table(200), Meta); // прогрів (шрифти, JIT)
        var sw = Stopwatch.StartNew();
        var pdf = _renderer.Render(Table(20_000), Meta);
        sw.Stop();
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "pdf-bench.txt"),
            $"20000 rows: {sw.ElapsedMilliseconds} ms, {pdf.Length / 1024} KB, pages {PageCount(pdf)}, managed {GC.GetTotalMemory(false) / 1024 / 1024} MB");
        Assert.True(PageCount(pdf) > 100);
    }
}
