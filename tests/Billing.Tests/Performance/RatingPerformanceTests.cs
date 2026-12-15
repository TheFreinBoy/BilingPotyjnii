using System.Diagnostics;
using Billing.Core.Billing;
using Billing.Tests.Support;

namespace Billing.Tests.Performance;

/// <summary>
/// NFR-P-2: онлайн-тарифікація трафіку має відповідати мережевому елементу не довше ніж за 300 мс.
/// Тест вимірює повний шлях BillingService.RateUsageAsync (пошук абонента, ліміти, списання з пакета,
/// запис споживання в SQLite) у процесі, без HTTP. Поріг p95 &lt; 300 мс навмисно «щедрий» для CI;
/// фактичні цифри (p95 ≈ 5–10 мс) — у docs/nfr-measurements.md.
/// </summary>
public sealed class RatingPerformanceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    [Trait("Category", "Performance")]
    public async Task RateUsage_200Requests_P95Under300Ms()
    {
        // Arrange
        const string phone = "+380671112233";
        var user = await _t.AddUserAsync(phone, balance: 500);
        await _t.AddPackageAsync(user, remaining: 100_000, daysLeft: 30);
        for (var i = 0; i < 10; i++) // прогрів: JIT, кеш моделі EF, пул з'єднань
            await _t.Billing.RateUsageAsync(new UsageRequest(phone, UsageKind.Data, 1));
        var samples = new List<double>(200);

        // Act
        for (var i = 0; i < 200; i++)
        {
            var sw = Stopwatch.StartNew();
            var r = await _t.Billing.RateUsageAsync(new UsageRequest(phone, UsageKind.Data, 1));
            samples.Add(sw.Elapsed.TotalMilliseconds);
            Assert.True(r.Allowed);
        }

        // Assert
        samples.Sort();
        var p95 = samples[(int)Math.Ceiling(0.95 * samples.Count) - 1];
        Assert.True(p95 < 300, $"p95 = {p95:F1} мс (вимога NFR-P-2: < 300 мс)");
    }
}
