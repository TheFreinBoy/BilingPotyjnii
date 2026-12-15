using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Tests.Support;
using Moq;

namespace Billing.Tests.Mocks;

/// <summary>
/// US19 · BILL-32: зовнішня залежність «SMS/Push-провайдер» (INotificationSender) передається через
/// конструктор і в тесті замінюється mock-об'єктом Moq. Перевіряємо взаємодію: чи викликано, скільки разів, з якими аргументами.
/// </summary>
public sealed class NotificationMockTests : IDisposable
{
    private readonly TestDb _t = new();
    private const string Phone = "+380671112233";

    public void Dispose() => _t.Dispose();

    private async Task ArrangeSubscriberWithLimitAsync(int limitMb = 1000)
    {
        var user = await _t.AddUserAsync(Phone, balance: 100);
        await _t.AddPackageAsync(user, 5000, 90);
        await _t.Billing.SetLimitAsync(user.Id, limitMb, Actor.System());
        _t.Sender.Invocations.Clear();
    }

    private Task<UsageResponse> UseAsync(int mb) => _t.Billing.RateUsageAsync(new UsageRequest(Phone, UsageKind.Data, mb));

    [Fact]
    public async Task RateUsage_Crossing80Percent_SendsWarningExactlyOnce()
    {
        await ArrangeSubscriberWithLimitAsync();

        await UseAsync(700);
        await UseAsync(100);

        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RateUsage_WarningMessage_ContainsPhoneTitleAndPercent()
    {
        await ArrangeSubscriberWithLimitAsync();

        await UseAsync(850);

        _t.Sender.Verify(s => s.SendAsync(
            It.Is<OutgoingMessage>(m => m.Recipient == Phone && m.Channel == NotificationChannel.Sms
                                        && m.Title == "Наближення до ліміту" && m.Body.Contains("85%")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RateUsage_SecondWarningInSameMonth_NotSentAgain()
    {
        await ArrangeSubscriberWithLimitAsync();
        await UseAsync(850);
        _t.Sender.Invocations.Clear();

        await UseAsync(50);

        _t.Sender.Verify(s => s.SendAsync(It.IsAny<OutgoingMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RateUsage_BelowThreshold_NoNotification()
    {
        await ArrangeSubscriberWithLimitAsync();

        await UseAsync(799);

        _t.Sender.Verify(s => s.SendAsync(It.IsAny<OutgoingMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RateUsage_NextMonth_WarningSentAgain()
    {
        await ArrangeSubscriberWithLimitAsync();
        await UseAsync(850);
        _t.Clock.Advance(TimeSpan.FromDays(31));
        _t.Sender.Invocations.Clear();

        await UseAsync(850);

        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms && m.Title == "Наближення до ліміту"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RateUsage_OverLimit_DeniedWithLimitExceededAndSingleAlert()
    {
        await ArrangeSubscriberWithLimitAsync();
        await UseAsync(1000);
        _t.Sender.Invocations.Clear();

        var first = await UseAsync(1);
        var second = await UseAsync(1);

        Assert.False(first.Allowed);
        Assert.Equal(ErrorCodes.LimitExceeded, first.Code);
        Assert.False(second.Allowed);
        _t.Sender.Verify(s => s.SendAsync(It.Is<OutgoingMessage>(m => m.Channel == NotificationChannel.Sms && m.Title == "Ліміт вичерпано"), It.IsAny<CancellationToken>()), Times.Once);
    }
}
