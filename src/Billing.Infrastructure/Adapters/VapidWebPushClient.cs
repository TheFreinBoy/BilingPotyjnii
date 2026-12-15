using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Core.Notifications;
using Billing.Core.Tariffs;
using Billing.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.Infrastructure.Adapters;

/// <summary>Налаштування Web Push. Порожні ключі — згенерувати й зберегти в БД (не в git).</summary>
public sealed class WebPushOptions
{
    public string? VapidPublicKey { get; set; }
    public string? VapidPrivateKey { get; set; }
    /// <summary>Контакт для push-сервісів (RFC 8292): mailto: або https: адреса.</summary>
    public string Subject { get; set; } = "mailto:admin@billing.test";
}

/// <summary>
/// Пара VAPID-ключів (ECDSA P-256). Пріоритет: конфігурація (Push__VapidPublicKey / Push__VapidPrivateKey)
/// → таблиця налаштувань БД → нова пара, яка одразу зберігається в БД. Тож підписки не «злітають» після рестарту.
/// </summary>
public sealed class VapidKeyStore(WebPushOptions options, IServiceScopeFactory scopes)
{
    public const string PublicSetting = "push.vapid.public";
    public const string PrivateSetting = "push.vapid.private";
    private readonly object _lock = new();
    private (string Public, string Private)? _keys;

    public (string Public, string Private) Keys
    {
        get
        {
            if (_keys is { } k) return k;
            lock (_lock)
            {
                return _keys ??= Load();
            }
        }
    }

    private (string, string) Load()
    {
        if (!string.IsNullOrWhiteSpace(options.VapidPublicKey) && !string.IsNullOrWhiteSpace(options.VapidPrivateKey))
            return (options.VapidPublicKey.Trim(), options.VapidPrivateKey.Trim());

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BillingDbContext>();
        var pub = db.Settings.FirstOrDefault(s => s.Key == PublicSetting)?.Value;
        var priv = db.Settings.FirstOrDefault(s => s.Key == PrivateSetting)?.Value;
        if (!string.IsNullOrEmpty(pub) && !string.IsNullOrEmpty(priv)) return (pub, priv);

        var generated = Generate();
        db.Settings.Add(new SystemSetting { Key = PublicSetting, Value = generated.Public });
        db.Settings.Add(new SystemSetting { Key = PrivateSetting, Value = generated.Private });
        db.SaveChanges();
        return generated;
    }

    /// <summary>Нова пара: публічний ключ — 65 байт (0x04‖X‖Y), приватний — 32 байти D, обидва base64url.</summary>
    public static (string Public, string Private) Generate()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(true);
        return (Base64Url.Encode(Uncompressed(p.Q)), Base64Url.Encode(p.D!));
    }

    internal static byte[] Uncompressed(ECPoint q)
    {
        var buf = new byte[65];
        buf[0] = 0x04;
        q.X!.CopyTo(buf, 1);
        q.Y!.CopyTo(buf, 33);
        return buf;
    }
}

/// <summary>
/// Доставка Web Push без сторонніх бібліотек: шифрування вмісту aes128gcm (RFC 8188 + RFC 8291)
/// і авторизація VAPID (RFC 8292, JWT ES256). Усе — вбудованими криптопримітивами .NET.
/// </summary>
public sealed class VapidWebPushClient(VapidKeyStore keys, WebPushOptions options, HttpClient http, TimeProvider clock) : IWebPushClient
{
    private const int RecordSize = 4096;

    public string PublicKey => keys.Keys.Public;

    public async Task<WebPushStatus> SendAsync(WebPushTarget target, string payload, CancellationToken ct = default)
    {
        byte[] body;
        try
        {
            body = Encrypt(Base64Url.Decode(target.P256dh), Base64Url.Decode(target.Auth), Encoding.UTF8.GetBytes(payload));
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            return WebPushStatus.Gone; // пошкоджені ключі підписки — її вже не відновити
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, target.Endpoint) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        req.Content.Headers.ContentEncoding.Add("aes128gcm");
        req.Headers.TryAddWithoutValidation("TTL", "86400");
        req.Headers.TryAddWithoutValidation("Urgency", "normal");
        req.Headers.TryAddWithoutValidation("Authorization", $"vapid t={VapidJwt(new Uri(target.Endpoint))}, k={keys.Keys.Public}");
        try
        {
            using var res = await http.SendAsync(req, ct);
            return res.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Gone => WebPushStatus.Gone,
                _ when res.IsSuccessStatusCode => WebPushStatus.Delivered,
                _ => WebPushStatus.Failed,
            };
        }
        catch (HttpRequestException) { return WebPushStatus.Failed; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return WebPushStatus.Failed; }
    }

    /// <summary>JWT ES256 для заголовка Authorization: aud — origin push-сервісу, exp — 12 год.</summary>
    public string VapidJwt(Uri endpoint)
    {
        var header = Base64Url.Encode(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"));
        var exp = clock.GetUtcNow().AddHours(12).ToUnixTimeSeconds();
        var claims = Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
            ["exp"] = exp,
            ["sub"] = options.Subject,
        }));
        var signingInput = Encoding.ASCII.GetBytes($"{header}.{claims}");
        using var ec = ECDsa.Create(PrivateParameters(keys.Keys.Public, keys.Keys.Private));
        var sig = ec.SignData(signingInput, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{header}.{claims}.{Base64Url.Encode(sig)}";
    }

    private static ECParameters PrivateParameters(string publicKey, string privateKey)
    {
        var pub = Base64Url.Decode(publicKey);
        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] },
            D = Base64Url.Decode(privateKey),
        };
    }

    /// <summary>
    /// RFC 8291: ECDH з ключем браузера → IKM через HKDF з auth-секретом → CEK і nonce через HKDF
    /// з випадковою сіллю → один запис AES-128-GCM із розділювачем 0x02. Заголовок: сіль‖rs‖idlen‖ключ сервера.
    /// </summary>
    public static byte[] Encrypt(byte[] uaPublic, byte[] authSecret, byte[] plaintext, byte[]? saltOverride = null, ECDiffieHellman? serverKey = null)
    {
        if (uaPublic.Length != 65 || uaPublic[0] != 0x04) throw new ArgumentException("Некоректний ключ p256dh.");
        if (authSecret.Length != 16) throw new ArgumentException("Некоректний секрет auth.");
        if (plaintext.Length > RecordSize - 17 - 86) throw new ArgumentException("Повідомлення завелике для одного запису.");

        using var server = serverKey ?? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var asPublic = VapidKeyStore.Uncompressed(server.ExportParameters(false).Q);
        using var ua = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = uaPublic[1..33], Y = uaPublic[33..65] },
        });
        var ecdhSecret = server.DeriveRawSecretAgreement(ua.PublicKey);

        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), uaPublic, asPublic);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret, keyInfo);
        var salt = saltOverride ?? RandomNumberGenerator.GetBytes(16);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        var padded = new byte[plaintext.Length + 1];
        plaintext.CopyTo(padded, 0);
        padded[^1] = 0x02; // останній (єдиний) запис
        var cipher = new byte[padded.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16))
            gcm.Encrypt(nonce, padded, cipher, tag);

        var header = new byte[16 + 4 + 1 + asPublic.Length];
        salt.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16, 4), RecordSize);
        header[20] = (byte)asPublic.Length;
        asPublic.CopyTo(header, 21);
        return Concat(header, cipher, tag);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var o = 0;
        foreach (var p in parts) { p.CopyTo(result, o); o += p.Length; }
        return result;
    }
}
