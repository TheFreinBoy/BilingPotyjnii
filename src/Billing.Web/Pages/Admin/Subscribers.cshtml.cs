using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Billing;
using Billing.Core.Tariffs;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Admin;

/// <summary>Абоненти: блокування, місячні/добові ліміти трафіку (Spec #17), тип розрахунків і регіон.</summary>
public class SubscribersModel(AdminService admin, BillingService billing, BillingDbContext db) : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Region { get; set; }
    [BindProperty(SupportsGet = true)] public AccountType? Type { get; set; }

    public List<User> Users { get; private set; } = [];
    public Dictionary<int, string> Tariffs { get; private set; } = [];
    public Dictionary<int, TrafficLimit> Limits { get; private set; } = [];

    private async Task LoadAsync()
    {
        Users = await admin.SubscribersAsync(Region, Type);
        Tariffs = await db.Subscriptions.Where(s => s.Status == SubscriptionStatus.Active).ToDictionaryAsync(s => s.UserId, s => s.TariffName);
        Limits = await db.TrafficLimits.ToDictionaryAsync(l => l.UserId);
    }

    public Task OnGetAsync() => LoadAsync();

    public Task<IActionResult> OnPostBlockAsync(int id, bool blocked) => Run(async () =>
    {
        await admin.SetBlockedAsync(id, blocked, Actor);
        Flash(blocked ? T["admin.subs.blocked"] : T["admin.subs.unblocked"]);
        return Back();
    }, LoadAsync);

    public Task<IActionResult> OnPostLimitAsync(int id, int limitMb, int dailyMb) => Run(async () =>
    {
        await billing.SetLimitsAsync(id, limitMb, dailyMb, Actor);
        Flash(T["admin.subs.limitSaved"]);
        return Back();
    }, LoadAsync);

    public Task<IActionResult> OnPostAccountAsync(int id, AccountType accountType, decimal creditLimit, string? subscriberRegion) => Run(async () =>
    {
        await admin.SetAccountAsync(id, accountType, creditLimit, subscriberRegion, Actor);
        Flash(T["account.saved"]);
        return Back();
    }, LoadAsync);

    private IActionResult Back() => RedirectToPage(new { Region, Type });
}
