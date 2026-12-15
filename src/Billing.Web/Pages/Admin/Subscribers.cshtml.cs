using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Tariffs;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Admin;

/// <summary>Абоненти: блокування та місячні ліміти трафіку (Spec #17).</summary>
public class SubscribersModel(AdminService admin, BillingService billing, BillingDbContext db) : AppPage
{
    public List<User> Users { get; private set; } = [];
    public Dictionary<int, string> Tariffs { get; private set; } = [];
    public Dictionary<int, int> Limits { get; private set; } = [];

    private async Task LoadAsync()
    {
        Users = await admin.SubscribersAsync();
        Tariffs = await db.Subscriptions.Where(s => s.Status == SubscriptionStatus.Active).ToDictionaryAsync(s => s.UserId, s => s.TariffName);
        Limits = await db.TrafficLimits.Where(l => l.MonthlyLimitMb > 0).ToDictionaryAsync(l => l.UserId, l => l.MonthlyLimitMb);
    }

    public Task OnGetAsync() => LoadAsync();

    public Task<IActionResult> OnPostBlockAsync(int id, bool blocked) => Run(async () =>
    {
        await admin.SetBlockedAsync(id, blocked, Actor);
        Flash(blocked ? T["admin.subs.blocked"] : T["admin.subs.unblocked"]);
        return RedirectToPage();
    }, LoadAsync);

    public Task<IActionResult> OnPostLimitAsync(int id, int limitMb) => Run(async () =>
    {
        await billing.SetLimitAsync(id, limitMb, Actor);
        Flash(T["admin.subs.limitSaved"]);
        return RedirectToPage();
    }, LoadAsync);
}
