namespace Billing.Core.Administration;

/// <summary>Метадані PDF-документа: заголовок, підзаголовок (період, абонент) і час формування (локальний, Київ).</summary>
public sealed record PdfMeta(string Title, string? Subtitle, DateTime GeneratedAtLocal, string GeneratedLabel = "Сформовано", string PageLabel = "Сторінка");

/// <summary>
/// Порт рендерингу табличних звітів у PDF (NFR-P-3, Spec #25). Реалізація — у шарі Infrastructure,
/// тож бізнес-логіка не залежить від конкретної PDF-бібліотеки.
/// </summary>
public interface IPdfRenderer
{
    /// <summary>A4 альбомна таблиця з повтором заголовка на кожній сторінці та нумерацією сторінок.</summary>
    byte[] Render(ReportTable table, PdfMeta meta);
}
