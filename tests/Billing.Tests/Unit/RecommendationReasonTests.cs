using Billing.Core.Recommendations;
using Billing.Core.Tariffs;

namespace Billing.Tests.Unit;

/// <summary>US20 · BILL-33: пояснення рекомендацій — ключі локалізації з аргументами замість готового тексту.</summary>
public class RecommendationReasonTests
{
    private static Tariff Tariff(int id, decimal price, int dataMb = 10240) => new()
    {
        Id = id, Name = "T" + id, MonthlyPrice = price, DataMbIncluded = dataMb, MinutesIncluded = 300, SmsIncluded = 100,
        ExtraMbPrice = 0.05m, ExtraMinutePrice = 1.5m, ExtraSmsPrice = 1m, RoamingMbPrice = 2m, IsActive = true,
    };

    [Fact]
    public void Explain_UsageFitsBundle_ReturnsFitsKeyWithBundleArgs()
    {
        var parts = RecommendationService.Explain(Tariff(1, 100), PriceCalculator.MonthlyCost(Tariff(1, 100), new UsageProfile(4000, 100, 0, 0)), new UsageProfile(4000, 100, 0, 0));

        Assert.Equal([ReasonPart.Fits, ReasonPart.DataReserve], parts.Select(p => p.Key));
        Assert.Equal([10.0, 300], parts[0].Args);
    }

    [Fact]
    public void Explain_OverBundleWithRoaming_ReturnsExtraAndRoamingAmounts()
    {
        var t = Tariff(1, 100, dataMb: 1024);
        var p = new UsageProfile(1124, 300, 100, 10);

        var parts = RecommendationService.Explain(t, PriceCalculator.MonthlyCost(t, p), p);

        Assert.Equal([ReasonPart.Extra, ReasonPart.Roaming], parts.Select(x => x.Key));
        Assert.Equal(5m, parts[0].Args[0]);
        Assert.Equal(20m, parts[1].Args[0]);
    }

    [Fact]
    public void Rank_CheaperAlternative_AddsCheaperKeyButNotForCurrentTariff()
    {
        var ranked = RecommendationService.Rank([Tariff(1, 100), Tariff(2, 300)], new UsageProfile(5000, 0, 0, 0), 2, 300m).ToList();

        Assert.Contains(ranked[0].Reasons, r => r.Key == ReasonPart.Cheaper && (decimal)r.Args[0] == 200m);
        Assert.DoesNotContain(ranked[1].Reasons, r => r.Key == ReasonPart.Cheaper);
    }

    [Fact]
    public void Reason_FallbackIsUkrainianText()
    {
        var r = RecommendationService.Rank([Tariff(1, 100)], new UsageProfile(4000, 100, 0, 0), null, null).Single();

        Assert.Equal("усе ваше споживання вміщується в пакет (10 ГБ, 300 хв); запас інтернету вдвічі більший за ваше споживання", r.Reason);
    }

    [Fact]
    public void Join_UsesLookupTemplatesAndMoneyFormatter()
    {
        var parts = new[] { new ReasonPart(ReasonPart.Extra, [12.5m]), new ReasonPart(ReasonPart.DataReserve, []) };
        var en = new Dictionary<string, string> { [ReasonPart.Extra] = "out-of-bundle charges {0}" };

        var text = ReasonPart.Join(parts, k => en.GetValueOrDefault(k), m => $"UAH {m:0.00}");

        Assert.Equal("out-of-bundle charges UAH 12.50; запас інтернету вдвічі більший за ваше споживання", text.Replace(',', '.'));
    }

    [Fact]
    public void UkrainianDefaults_MatchStaff2Resources()
    {
        var root = FindRepoRoot();
        var uk = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "src", "Billing.Web", "Resources", "i18n", "uk", "staff2.json")))!;
        var en = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "src", "Billing.Web", "Resources", "i18n", "en", "staff2.json")))!;

        foreach (var (key, text) in ReasonPart.Ukrainian)
        {
            Assert.Equal(text, uk[key]);
            Assert.True(en.ContainsKey(key), key);
        }
        Assert.Equal(uk.Keys.Order(), en.Keys.Order());
    }

    private static string FindRepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
}
