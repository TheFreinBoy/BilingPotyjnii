using Billing.Core.Accounts;
using Billing.Core.Administration;
using Billing.Core.Payments;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Billing.Web.Pages.Admin;

/// <summary>Пошук транзакцій, перехід до рефанду, ручне коригування балансу (Spec #23, #24).</summary>
public class TransactionsModel(AdminService admin, PaymentService payments, BillingDbContext db) : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Phone { get; set; }
    [BindProperty(SupportsGet = true)] public TransactionType? Type { get; set; }
    public List<FinancialTransaction> Items { get; private set; } = [];
    public Dictionary<int, string> Phones { get; private set; } = [];

    [BindProperty] public string? AdjustPhone { get; set; }
    [BindProperty] public string? AdjustAmount { get; set; }
    [BindProperty] public string? AdjustReason { get; set; }

    private async Task LoadAsync()
    {
        Items = await admin.FindTransactionsAsync(Phone, Type);
        var ids = Items.Select(t => t.UserId).Distinct().ToList();
        Phones = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Phone);
    }

    public Task OnGetAsync() => LoadAsync();

    public Task<IActionResult> OnPostAdjustAsync() => Run(async () =>
    {
        var phone = PhoneNumber.Normalize(AdjustPhone);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone && u.Role == UserRole.Subscriber)
                   ?? throw new Billing.Core.Common.NotFoundException(Billing.Core.Common.ErrorCodes.UserNotFound, "Абонента не знайдено.");
        var tx = await payments.AdjustBalanceAsync(user.Id, StaffInput.Dec(AdjustAmount, T["col.amount"]), AdjustReason ?? "", Actor);
        Flash(T["admin.tx.adjusted", Fmt.Money(tx.BalanceAfter)]);
        return Redirect($"/Admin/Transactions?Phone={Uri.EscapeDataString(phone)}");
    }, LoadAsync);
}
