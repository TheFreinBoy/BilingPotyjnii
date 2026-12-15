using Billing.Core.Billing;
using Billing.Core.Recommendations;
using Billing.Core.Tariffs;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>
/// Симулятор мережевих подій: ручна тарифікація, імпорт CSV (Spec #4, #26),
/// фонові джоби та імітація збою для перевірки моніторингу (Spec #25).
/// </summary>
public class NetworkModel(BillingService billing, TariffService tariffs, RecommendationService recommendations) : AppPage
{
    [BindProperty] public string? Phone { get; set; } = "+380671112233";
    [BindProperty] public UsageKind Kind { get; set; } = UsageKind.Data;
    [BindProperty] public int Amount { get; set; } = 100;
    [BindProperty] public string? Csv { get; set; }
    public UsageResponse? Last { get; private set; }
    public ImportResult? Import { get; private set; }

    public void OnGet() { }

    public Task<IActionResult> OnPostRateAsync() => Run(async () =>
    {
        Last = await billing.RateUsageAsync(new UsageRequest(Phone ?? "", Kind, Amount, UsageSource.Manual, "Admin simulator"));
        return Page();
    });

    public Task<IActionResult> OnPostImportAsync(IFormFile? file) => Run(async () =>
    {
        var text = Csv;
        if (file is { Length: > 0 })
        {
            if (file.Length > 1_000_000) throw new Billing.Core.Common.ValidationException(Billing.Core.Common.ErrorCodes.InvalidImport, "Файл завеликий (макс. 1 МБ).");
            using var reader = new StreamReader(file.OpenReadStream());
            text = await reader.ReadToEndAsync();
        }
        Import = await billing.ImportUsageCsvAsync(text ?? "", Actor);
        return Page();
    });

    public Task<IActionResult> OnPostPeriodEndAsync() => Run(async () =>
    {
        var r = await tariffs.RunPeriodEndAsync();
        Flash(T["admin.net.periodEndDone", r.Renewed, r.Switched, r.Failed, r.Expired]);
        return RedirectToPage();
    });

    public Task<IActionResult> OnPostRecommendAsync() => Run(async () =>
    {
        var n = await recommendations.SendBetterTariffNotificationsAsync();
        Flash(T["admin.net.recommendDone", n]);
        return RedirectToPage();
    });

    /// <summary>Імітація критичного збою: виняток проходить через MonitoringMiddleware → алерт адміну.</summary>
    public IActionResult OnPostFail() => throw new InvalidOperationException("Simulated database failure");
}
