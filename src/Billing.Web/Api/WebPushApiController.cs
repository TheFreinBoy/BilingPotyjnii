using Billing.Core.Notifications;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Web.Api;

/// <summary>
/// Підписки браузера абонента на Web Push (PWA, wwwroot/js/pwa.js). Запити з cookie-сесії, тому
/// POST/DELETE вимагають антифорджері-токен у заголовку RequestVerificationToken (CSRF).
/// </summary>
[ApiController]
[Route("api/me/push")]
[Authorize(Policy = Policies.Subscriber)]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class WebPushApiController(WebPushService push) : ControllerBase
{
    /// <summary>Публічний VAPID-ключ та кількість підписаних пристроїв.</summary>
    [HttpGet]
    public async Task<PushConfigDto> Get(CancellationToken ct) =>
        new(push.PublicKey, await push.CountAsync(User.UserId(), ct));

    [HttpPost("subscribe")]
    [ValidateAntiForgeryToken]
    public async Task<ActionResult> Subscribe([FromBody] PushSubscriptionDto dto, CancellationToken ct)
    {
        await push.SubscribeAsync(User.UserId(), dto.Endpoint ?? "", dto.Keys?.P256dh ?? "", dto.Keys?.Auth ?? "",
            Request.Headers.UserAgent.ToString(), ct);
        return NoContent();
    }

    [HttpPost("unsubscribe")]
    [ValidateAntiForgeryToken]
    public async Task<ActionResult> Unsubscribe([FromBody] PushSubscriptionDto dto, CancellationToken ct)
    {
        await push.UnsubscribeAsync(User.UserId(), dto.Endpoint ?? "", ct);
        return NoContent();
    }
}

public sealed record PushConfigDto(string PublicKey, int Devices);
public sealed record PushKeysDto(string? P256dh, string? Auth);
/// <summary>Формат PushSubscription.toJSON() браузера.</summary>
public sealed record PushSubscriptionDto(string? Endpoint, PushKeysDto? Keys);
