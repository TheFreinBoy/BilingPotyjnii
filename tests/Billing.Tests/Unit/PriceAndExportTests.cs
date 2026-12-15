using System.IO.Compression;
using System.Text;
using Billing.Core.Administration;
using Billing.Core.Recommendations;
using Billing.Core.Tariffs;

namespace Billing.Tests.Unit;

/// <summary>US20 · BILL-33 (калькулятор ціни) та US28 · BILL-41 (експорт звітів).</summary>
public class PriceAndExportTests
{
    private static Tariff Tariff(int dataMb = 10240, decimal extraMb = 0.05m) => new()
    {
        Id = 1, Name = "T", MonthlyPrice = 150m, DataMbIncluded = dataMb, MinutesIncluded = 300, SmsIncluded = 100,
        ExtraMbPrice = extraMb, ExtraMinutePrice = 1.5m, ExtraSmsPrice = 1m, RoamingMbPrice = 2m, IsActive = true,
    };

    [Fact]
    public void MonthlyCost_WithinPackages_OnlySubscription()
    {
        var cost = PriceCalculator.MonthlyCost(Tariff(), new UsageProfile(10240, 300, 100, 0));

        Assert.Equal(150m, cost.Total);
    }

    [Fact]
    public void MonthlyCost_Overage_AddsExtrasAndRoaming()
    {
        var cost = PriceCalculator.MonthlyCost(Tariff(), new UsageProfile(10240 + 100, 310, 105, 10));

        Assert.Equal(5m, cost.ExtraData);
        Assert.Equal(15m, cost.ExtraVoice);
        Assert.Equal(5m, cost.ExtraSms);
        Assert.Equal(20m, cost.Roaming);
        Assert.Equal(195m, cost.Total);
    }

    [Fact]
    public void MonthlyCost_OverageWithoutPrice_DataBlocked()
    {
        Assert.True(PriceCalculator.MonthlyCost(Tariff(extraMb: 0), new UsageProfile(20000, 0, 0, 0)).DataBlocked);
    }

    [Fact]
    public void Rank_ReturnsCheapestFirstAndExcludesBlocked()
    {
        var cheap = Tariff(); cheap.Id = 1; cheap.MonthlyPrice = 100;
        var expensive = Tariff(); expensive.Id = 2; expensive.MonthlyPrice = 300;
        var blocked = Tariff(dataMb: 1, extraMb: 0); blocked.Id = 3; blocked.MonthlyPrice = 10;

        var ranked = RecommendationService.Rank([expensive, blocked, cheap], new UsageProfile(5000, 0, 0, 0), 2, 300m).ToList();

        Assert.Equal([1, 2], ranked.Select(r => r.Tariff.Id));
        Assert.Equal(200m, ranked[0].Savings);
        Assert.True(ranked[1].IsCurrent);
    }

    private static readonly ReportTable Table = new("Звіт", ["Назва", "Сума"],
    [
        ["просто", 10.5m],
        ["з;крапкою з комою", 1m],
        ["з \"лапками\"", null],
    ]);

    [Fact]
    public void ToCsv_StartsWithBomAndEscapesSeparators()
    {
        var bytes = TableExport.ToCsv(Table);

        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes[3..]);
        Assert.Contains("Назва;Сума", text);
        Assert.Contains("просто;10.50", text);
        Assert.Contains("\"з;крапкою з комою\";1.00", text);
        Assert.Contains("\"з \"\"лапками\"\"\";", text);
    }

    [Fact]
    public void ToXlsx_IsZipWithWorksheet()
    {
        using var zip = new ZipArchive(new MemoryStream(TableExport.ToXlsx(Table)));

        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml");
        Assert.NotNull(sheet);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        using var reader = new StreamReader(sheet!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("з;крапкою з комою", xml);
        Assert.Contains("<v>10.5</v>", xml);
    }
}
