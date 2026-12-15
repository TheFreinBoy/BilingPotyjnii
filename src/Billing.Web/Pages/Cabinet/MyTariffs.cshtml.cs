using Billing.Core.Tariffs;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Мої тарифи: активний, автопродовження, запланований перехід, історія (FR 2.1.5, 2.5.4; US7, US9).</summary>
public class MyTariffsModel(TariffService tariffs) : AppPage
{
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }

    public Subscription? Active { get; private set; }
    public Subscription? Scheduled { get; private set; }
    public List<Subscription> History { get; private set; } = [];

    private async Task LoadAsync()
    {
        Active = await tariffs.ActiveAsync(UserId);
        Scheduled = await tariffs.ScheduledAsync(UserId);
        DateTime? from = From is null ? null : DateTime.SpecifyKind(From.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        DateTime? to = To is null ? null : DateTime.SpecifyKind(To.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        History = await tariffs.HistoryAsync(UserId, from, to);
    }

    public async Task OnGetAsync() => await LoadAsync();

    public Task<IActionResult> OnPostAutoRenewAsync(int subscriptionId, bool enabled) => Run(async () =>
    {
        await tariffs.SetAutoRenewAsync(UserId, subscriptionId, enabled);
        Flash(enabled ? T["cabinet.my.autoRenewOn"] : T["cabinet.my.autoRenewOff"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostCancelScheduledAsync() => Run(async () =>
    {
        await tariffs.CancelScheduledAsync(UserId);
        Flash(T["cabinet.my.scheduledCancelled"], "info");
        return RedirectToPage();
    }, LoadAsync);

    /// <summary>Демонстрація джобу «Закінчення періоду» (Spec #9).</summary>
    public Task<IActionResult> OnPostFastForwardAsync() => Run(async () =>
    {
        await tariffs.FastForwardAsync(UserId);
        var r = await tariffs.RunPeriodEndAsync(UserId);
        Flash(T["cabinet.my.jobResult", r.Renewed, r.Switched, r.Failed, r.Expired], r.Failed > 0 ? "warning" : "success");
        return RedirectToPage();
    }, LoadAsync);

    public static string Badge(SubscriptionStatus s) => s switch
    {
        SubscriptionStatus.Active => "badge-success",
        SubscriptionStatus.Scheduled => "badge-info",
        SubscriptionStatus.PendingPayment => "badge-warning",
        _ => "badge-muted",
    };
}
