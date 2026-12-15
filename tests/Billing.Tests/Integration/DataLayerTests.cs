using Billing.Core.Payments;
using Billing.Core.Tariffs;
using Billing.Core.Common;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Billing.Tests.Integration;

/// <summary>Інтеграційні тести рівня зберігання даних: EF Core + SQLite у пам'яті.</summary>
public sealed class DataLayerTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    private FinancialTransaction Tx(int userId, decimal amount, DateTime at, string? ext = null) => new()
    {
        UserId = userId, Type = TransactionType.TopUp, Channel = PaymentChannel.Card, Amount = amount, MoneyAmount = amount,
        ExternalId = ext, CreatedAt = at, Description = $"tx {amount}",
    };

    [Fact]
    public async Task AddTransaction_PersistedAndReadBack()
    {
        var user = await _t.AddUserAsync();

        _t.Db.Transactions.Add(Tx(user.Id, 123.45m, _t.Now));
        await _t.Db.SaveChangesAsync();

        await using var fresh = _t.NewContext();
        var saved = await fresh.Transactions.SingleAsync();
        Assert.Equal(123.45m, saved.Amount);
        Assert.Equal(DateTimeKind.Utc, saved.CreatedAt.Kind);
    }

    [Fact]
    public async Task EditTariff_ViaService_VersionIncrementsAndValuesSaved()
    {
        var tariff = await _t.AddTariffAsync(price: 150m);
        var input = new TariffInput("Смарт 200", "оновлено", 199.99m, 400, 100, 20480, 0.03m, 1m, 1m, 2m, TariffFocus.Internet, null);

        await _t.Tariffs.UpdateAsync(tariff.Id, input, Actor.System());

        await using var fresh = _t.NewContext();
        var saved = await fresh.Tariffs.SingleAsync();
        Assert.Equal(2, saved.Version);
        Assert.Equal(199.99m, saved.MonthlyPrice);
        Assert.Equal("Смарт 200", saved.Name);
    }

    [Fact]
    public async Task DeleteTransaction_RemovedFromDatabase()
    {
        var user = await _t.AddUserAsync();
        var tx = Tx(user.Id, 10m, _t.Now);
        _t.Db.Transactions.Add(tx);
        await _t.Db.SaveChangesAsync();

        _t.Db.Transactions.Remove(tx);
        await _t.Db.SaveChangesAsync();

        await using var fresh = _t.NewContext();
        Assert.False(await fresh.Transactions.AnyAsync());
    }

    [Fact]
    public async Task TransactionsByPeriod_OnlyInsidePeriod_NewestFirst()
    {
        var user = await _t.AddUserAsync();
        var start = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        _t.Db.Transactions.AddRange(
            Tx(user.Id, 1, start.AddDays(-1)),
            Tx(user.Id, 2, start.AddDays(2)),
            Tx(user.Id, 3, start.AddDays(9)),
            Tx(user.Id, 4, start.AddDays(5)),
            Tx(user.Id, 5, start.AddMonths(1)));
        await _t.Db.SaveChangesAsync();

        var list = await _t.Payments.TransactionsAsync(user.Id, start, start.AddMonths(1));

        Assert.Equal([3m, 4m, 2m], list.Select(t => t.Amount));
    }

    [Fact]
    public async Task UniqueExternalId_DuplicateRejectedByDatabase()
    {
        var user = await _t.AddUserAsync();
        _t.Db.Transactions.Add(Tx(user.Id, 10, _t.Now, "PROV-1"));
        await _t.Db.SaveChangesAsync();

        _t.Db.Transactions.Add(Tx(user.Id, 10, _t.Now, "PROV-1"));

        await Assert.ThrowsAsync<DbUpdateException>(() => _t.Db.SaveChangesAsync());
    }

    [Fact]
    public async Task DecimalConverter_KeepsPrecisionAndComparesNumerically()
    {
        var user = await _t.AddUserAsync();
        _t.Db.Transactions.AddRange(Tx(user.Id, 0.0001m, _t.Now), Tx(user.Id, 9m, _t.Now), Tx(user.Id, 10m, _t.Now));
        await _t.Db.SaveChangesAsync();

        await using var fresh = _t.NewContext();
        var greaterThanNine = await fresh.Transactions.Where(t => t.Amount > 9m).Select(t => t.Amount).ToListAsync();
        var sorted = await fresh.Transactions.OrderBy(t => t.Amount).Select(t => t.Amount).ToListAsync();

        Assert.Equal([10m], greaterThanNine);
        Assert.Equal([0.0001m, 9m, 10m], sorted);
    }
}
