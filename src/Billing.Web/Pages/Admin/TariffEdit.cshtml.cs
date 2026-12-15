using Billing.Core.Accounts;
using Billing.Core.Tariffs;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Pages.Admin;

/// <summary>Створення / редагування тарифу з версіюванням та effective-date (FR 1.1.1, 1.1.2, 1.1.4).</summary>
public class TariffEditModel(TariffService tariffs) : AppPage
{
    [BindProperty(SupportsGet = true)] public int? Id { get; set; }
    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? MonthlyPrice { get; set; }
    [BindProperty] public string? DataGb { get; set; }
    [BindProperty] public int MinutesIncluded { get; set; }
    [BindProperty] public int SmsIncluded { get; set; }
    [BindProperty] public string? ExtraMbPrice { get; set; }
    [BindProperty] public string? ExtraMinutePrice { get; set; }
    [BindProperty] public string? ExtraSmsPrice { get; set; }
    [BindProperty] public string? RoamingMbPrice { get; set; }
    [BindProperty] public TariffFocus Focus { get; set; }
    [BindProperty] public SubscriberCategory? TargetCategory { get; set; }
    [BindProperty] public AccountType? AccountType { get; set; }
    [BindProperty] public DateTime? EffectiveFrom { get; set; }
    public int Version { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is null) { EffectiveFrom = DateTime.UtcNow.Date; ExtraMbPrice = "0.03"; ExtraMinutePrice = "1.2"; ExtraSmsPrice = "1"; RoamingMbPrice = "0.2"; MonthlyPrice = "100"; DataGb = "5"; return Page(); }
        return await Run(async () =>
        {
            var t = await tariffs.GetAsync(Id.Value);
            Name = t.Name; Description = t.Description; MonthlyPrice = StaffInput.Str(t.MonthlyPrice); DataGb = StaffInput.Str(t.DataMbIncluded / 1024m);
            MinutesIncluded = t.MinutesIncluded; SmsIncluded = t.SmsIncluded; ExtraMbPrice = StaffInput.Str(t.ExtraMbPrice); ExtraMinutePrice = StaffInput.Str(t.ExtraMinutePrice);
            ExtraSmsPrice = StaffInput.Str(t.ExtraSmsPrice); RoamingMbPrice = StaffInput.Str(t.RoamingMbPrice); Focus = t.Focus; TargetCategory = t.TargetCategory; AccountType = t.AccountType;
            EffectiveFrom = Fmt.Local(t.EffectiveFrom).Date; Version = t.Version;
            return Page();
        });
    }

    public Task<IActionResult> OnPostAsync() => Run(async () =>
    {
        var input = new TariffInput(Name, Description ?? "", StaffInput.Dec(MonthlyPrice, T["admin.tariffs.price"]), MinutesIncluded, SmsIncluded,
            (int)Math.Round(StaffInput.Dec(DataGb, T["admin.tariffs.dataGb"]) * 1024),
            StaffInput.Dec(ExtraMbPrice, T["admin.tariffs.extraMb"]), StaffInput.Dec(ExtraMinutePrice, T["admin.tariffs.extraMin"]),
            StaffInput.Dec(ExtraSmsPrice, T["admin.tariffs.extraSms"]), StaffInput.Dec(RoamingMbPrice, T["admin.tariffs.roaming"]), Focus, TargetCategory,
            EffectiveFrom is null ? null : DateTime.SpecifyKind(EffectiveFrom.Value, DateTimeKind.Local), AccountType);
        var t = Id is null ? await tariffs.CreateAsync(input, Actor) : await tariffs.UpdateAsync(Id.Value, input, Actor);
        Flash(T["admin.tariffs.saved", t.Name, t.Version]);
        return RedirectToPage("/Admin/Tariffs");
    });
}
