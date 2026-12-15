using System.Threading.Channels;
using Billing.Core.Notifications;

namespace Billing.Web.Infrastructure;

/// <summary>Черга Web Push у пам'яті: подія лише ставить повідомлення в чергу, запит не чекає push-сервіс.</summary>
public sealed class WebPushQueue : IWebPushQueue
{
    private readonly Channel<WebPushMessage> _channel =
        Channel.CreateBounded<WebPushMessage>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public ChannelReader<WebPushMessage> Reader => _channel.Reader;

    public void Enqueue(WebPushMessage message) => _channel.Writer.TryWrite(message);
}

/// <summary>Фонова доставка Web Push на всі пристрої абонента (у власному scope з окремим DbContext).</summary>
public sealed class WebPushDispatcher(WebPushQueue queue, IServiceScopeFactory scopes, ILogger<WebPushDispatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var push = scope.ServiceProvider.GetRequiredService<WebPushService>();
                var delivered = await push.DeliverAsync(message, stoppingToken);
                if (delivered > 0) log.LogInformation("Web Push {Tag} доставлено на {Count} пристр. абонента {UserId}", message.Tag, delivered, message.UserId);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Web Push для абонента {UserId} не доставлено", message.UserId);
            }
        }
    }
}
