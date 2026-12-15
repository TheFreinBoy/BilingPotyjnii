using Billing.Core.Notifications;
using Billing.Core.Recommendations;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>US20 · BILL-33: сповіщення про вигідніший тариф мовою абонента (через порт ITextLocalizer).</summary>
public sealed class LocalizedRecommendationTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private RecommendationService Service(ITextLocalizer localizer) =>
        new(_t.Db, new NotificationService(_t.Db, _t.Sender.Object, _t.Templates, _t.Clock, localizer), _t.Clock);

    [Fact]
    public async Task BetterTariff_EnglishSubscriber_GetsEnglishTitleBodyAndReason()
    {
        var user = await _t.AddUserAsync(balance: 100);
        user.Language = "en";
        var expensive = await _t.AddTariffAsync("Дорогий", 400m);
        await _t.AddTariffAsync("Дешевий", 100m);
        await _t.AddActiveSubscriptionAsync(user, expensive);
        var en = new Dictionary<string, string>
        {
            ["notif.better_tariff.title"] = "A better plan is available",
            ["notif.better_tariff.body"] = "{tariff}: {cost} instead of {current} — {reason}",
            [ReasonPart.Fits] = "fits the bundle ({0} GB, {1} min)",
            [ReasonPart.Cheaper] = "{0} cheaper",
        };
        var localizer = new Mock<ITextLocalizer>();
        localizer.Setup(l => l.Get("en", It.IsAny<string>())).Returns((string _, string k) => en.GetValueOrDefault(k));

        Assert.Equal(1, await Service(localizer.Object).SendBetterTariffNotificationsAsync());

        var n = await _t.NewContext().Notifications.SingleAsync(x => x.Type == NotificationTypes.BetterTariff);
        Assert.Equal("A better plan is available", n.Title);
        Assert.StartsWith("Дешевий: ", n.Body);
        Assert.Contains("fits the bundle (10 GB", n.Body);
        Assert.Contains("cheaper", n.Body);
        Assert.DoesNotContain("пакет", n.Body);
    }

    [Fact]
    public async Task BetterTariff_NoTranslation_FallsBackToUkrainian()
    {
        var user = await _t.AddUserAsync(balance: 100);
        var expensive = await _t.AddTariffAsync("Дорогий", 400m);
        await _t.AddTariffAsync("Дешевий", 100m);
        await _t.AddActiveSubscriptionAsync(user, expensive);

        await Service(Mock.Of<ITextLocalizer>()).SendBetterTariffNotificationsAsync();

        var n = await _t.NewContext().Notifications.SingleAsync(x => x.Type == NotificationTypes.BetterTariff);
        Assert.Equal("Є вигідніший тариф", n.Title);
        Assert.Contains("дешевше за поточний тариф на", n.Body);
    }
}
