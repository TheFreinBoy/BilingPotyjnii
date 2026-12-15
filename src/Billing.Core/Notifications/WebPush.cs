using System.Text.Json;
using Billing.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Notifications;

/// <summary>
/// Підписка браузера на Web Push (W3C Push API): endpoint push-сервісу браузера та ключі шифрування
/// (p256dh — публічний ключ ECDH P-256 браузера, auth — 16-байтовий секрет). Одна на пристрій/браузер.
/// </summary>
public class PushSubscription
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public string? UserAgent { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
}

/// <summary>Куди і з якими ключами шифрувати повідомлення (RFC 8291).</summary>
public sealed record WebPushTarget(string Endpoint, string P256dh, string Auth);

public enum WebPushStatus { Delivered, Gone, Failed }

/// <summary>Порт доставки Web Push (реалізація з VAPID і aes128gcm — у Billing.Infrastructure).</summary>
public interface IWebPushClient
{
    /// <summary>Публічний VAPID-ключ (base64url, 65 байт) для pushManager.subscribe({ applicationServerKey }).</summary>
    string PublicKey { get; }
    Task<WebPushStatus> SendAsync(WebPushTarget target, string payload, CancellationToken ct = default);
}

/// <summary>Черга фонової доставки: відправлення не затримує запит, у якому сталася подія.</summary>
public interface IWebPushQueue
{
    void Enqueue(WebPushMessage message);
}

public sealed record WebPushMessage(int UserId, string Title, string Body, string Url, string Tag);

/// <summary>Керування підписками та доставка Web Push усім пристроям абонента.</summary>
public sealed class WebPushService(IBillingDb db, IWebPushClient client, TimeProvider clock)
{
    public const int MaxPerUser = 10;

    public string PublicKey => client.PublicKey;

    public static bool IsValidEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && endpoint!.Length <= 1000;

    private static bool IsBase64Url(string? s, int minBytes, int maxBytes)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 200) return false;
        try
        {
            var bytes = Base64Url.Decode(s);
            return bytes.Length >= minBytes && bytes.Length <= maxBytes;
        }
        catch (FormatException) { return false; }
    }

    /// <summary>Додає або оновлює підписку (той самий endpoint переходить до поточного абонента).</summary>
    public async Task<PushSubscription> SubscribeAsync(int userId, string endpoint, string p256dh, string auth, string? userAgent, CancellationToken ct = default)
    {
        if (!IsValidEndpoint(endpoint) || !IsBase64Url(p256dh, 65, 65) || !IsBase64Url(auth, 16, 16))
            throw new ValidationException(ErrorCodes.InvalidPushSubscription, "Некоректна підписка на push-сповіщення.");
        var sub = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == endpoint, ct);
        if (sub is null)
        {
            var count = await db.PushSubscriptions.CountAsync(s => s.UserId == userId, ct);
            if (count >= MaxPerUser)
            {
                var oldest = await db.PushSubscriptions.Where(s => s.UserId == userId).OrderBy(s => s.CreatedAt).FirstAsync(ct);
                db.PushSubscriptions.Remove(oldest);
            }
            sub = new PushSubscription { Endpoint = endpoint, CreatedAt = clock.Now() };
            db.PushSubscriptions.Add(sub);
        }
        sub.UserId = userId;
        sub.P256dh = p256dh;
        sub.Auth = auth;
        sub.UserAgent = userAgent is { Length: > 300 } ? userAgent[..300] : userAgent;
        await db.SaveChangesAsync(ct);
        return sub;
    }

    public async Task<bool> UnsubscribeAsync(int userId, string endpoint, CancellationToken ct = default)
    {
        var sub = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.UserId == userId && s.Endpoint == endpoint, ct);
        if (sub is null) return false;
        db.PushSubscriptions.Remove(sub);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public Task<int> CountAsync(int userId, CancellationToken ct = default) =>
        db.PushSubscriptions.CountAsync(s => s.UserId == userId, ct);

    public static string Payload(WebPushMessage m) =>
        JsonSerializer.Serialize(new { title = m.Title, body = m.Body, url = m.Url, tag = m.Tag });

    /// <summary>
    /// Надсилає повідомлення на всі пристрої абонента. Підписки, які push-сервіс назвав недійсними
    /// (404/410 Gone), видаляються. Повертає кількість доставлених.
    /// </summary>
    public async Task<int> DeliverAsync(WebPushMessage message, CancellationToken ct = default)
    {
        var subs = await db.PushSubscriptions.Where(s => s.UserId == message.UserId).ToListAsync(ct);
        if (subs.Count == 0) return 0;
        var payload = Payload(message);
        var delivered = 0;
        foreach (var s in subs)
        {
            var status = await client.SendAsync(new WebPushTarget(s.Endpoint, s.P256dh, s.Auth), payload, ct);
            switch (status)
            {
                case WebPushStatus.Delivered: delivered++; s.LastSuccessAt = clock.Now(); break;
                case WebPushStatus.Gone: db.PushSubscriptions.Remove(s); break;
            }
        }
        await db.SaveChangesAsync(ct);
        return delivered;
    }
}

/// <summary>Base64url без доповнення (RFC 4648 §5) — формат ключів Push API.</summary>
public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        b += (b.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException("Некоректний base64url.") };
        return Convert.FromBase64String(b);
    }
}
