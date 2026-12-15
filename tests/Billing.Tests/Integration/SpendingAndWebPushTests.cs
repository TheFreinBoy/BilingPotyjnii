using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Core.Accounts;
using Billing.Core.Billing;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Payments;
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Billing.Tests.Integration;

/// <summary>
/// Графік «Витрати за місяцями» (SpendingService) і справжній Web Push: підписки, доставка на всі
/// пристрої, прибирання недійсних (404/410), черга з NotificationService, шифрування aes128gcm та VAPID.
/// </summary>
public sealed class SpendingAndWebPushTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Mock<IWebPushClient> _client = new();
    private readonly WebPushService _push;

    // Справжні ключі браузера (P-256) для валідних підписок.
    private static readonly ECDiffieHellman Ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private static readonly string P256dh = Base64Url.Encode(Uncompressed(Ua.ExportParameters(false).Q));
    private static readonly string Auth = Base64Url.Encode(new byte[16] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });

    public SpendingAndWebPushTests()
    {
        _client.SetupGet(c => c.PublicKey).Returns("PUB");
        _push = new WebPushService(_t.Db, _client.Object, _t.Clock);
    }

    public void Dispose() => _t.Dispose();

    private static byte[] Uncompressed(ECPoint q) => [0x04, .. q.X!, .. q.Y!];

    private void AddTx(int userId, TransactionType type, decimal amount, DateTime at, int? tariffId = null, string description = "",
        TransactionStatus status = TransactionStatus.Completed) =>
        _t.Db.Transactions.Add(new FinancialTransaction
        {
            UserId = userId, Type = type, Amount = amount, MoneyAmount = amount, Status = status, TariffId = tariffId,
            Description = description, CreatedAt = at, Channel = PaymentChannel.Balance,
        });

    // ---------- Витрати за місяцями ----------

    [Theory]
    [InlineData(TransactionType.TopUp, null, "Поповнення", SpendingService.SpendKind.TopUp)]
    [InlineData(TransactionType.ExternalPayment, 1, "Тариф", SpendingService.SpendKind.Subscription)]
    [InlineData(TransactionType.Charge, 1, "Автопродовження «Смарт»", SpendingService.SpendKind.Subscription)]
    [InlineData(TransactionType.Charge, 1, "Інтернет поза пакетом: 120 МБ", SpendingService.SpendKind.Usage)]
    [InlineData(TransactionType.Charge, null, "Додатковий пакет «5 ГБ»", SpendingService.SpendKind.Addon)]
    public void Classify_ByTypeTariffAndDescription(TransactionType type, int? tariffId, string description, SpendingService.SpendKind expected)
    {
        // Act
        var kind = SpendingService.Classify(type, tariffId, description);

        // Assert
        Assert.Equal(expected, kind);
    }

    [Fact]
    public async Task Monthly_GroupsByMonthAndKind_IgnoresRefundedAndOtherUsers()
    {
        // Arrange — «зараз» 15.10.2026
        var user = await _t.AddUserAsync();
        var other = await _t.AddUserAsync("+380501112233");
        var sep = new DateTime(2026, 9, 10, 10, 0, 0, DateTimeKind.Utc);
        AddTx(user.Id, TransactionType.Charge, 320, sep, tariffId: 1, description: "Автопродовження «Смарт»");
        AddTx(user.Id, TransactionType.Charge, 80, sep.AddDays(5), description: "Додатковий пакет «5 ГБ»");
        AddTx(user.Id, TransactionType.Charge, 12.5m, sep.AddDays(6), tariffId: 1, description: "Дзвінки поза пакетом: 15 хв");
        AddTx(user.Id, TransactionType.TopUp, 500, sep.AddDays(-1));
        AddTx(user.Id, TransactionType.TopUp, 900, sep.AddDays(1), status: TransactionStatus.Refunded);
        AddTx(user.Id, TransactionType.Charge, 290, new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), tariffId: 1, description: "Автопродовження");
        AddTx(user.Id, TransactionType.Charge, 999, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), tariffId: 1); // поза вікном
        AddTx(other.Id, TransactionType.Charge, 777, sep, tariffId: 1);
        await _t.Db.SaveChangesAsync();
        var spending = new SpendingService(_t.Db, _t.Clock);

        // Act
        var months = await spending.MonthlyAsync(user.Id, 6);

        // Assert
        Assert.Equal(6, months.Count);
        Assert.Equal("2026-05", months[0].Key);
        Assert.Equal("2026-10", months[^1].Key);
        var september = months.Single(m => m.Key == "2026-09");
        Assert.Equal(320m, september.Subscription);
        Assert.Equal(80m, september.Addons);
        Assert.Equal(12.5m, september.Usage);
        Assert.Equal(412.5m, september.Total);
        Assert.Equal(500m, september.TopUps);
        Assert.Equal(290m, months[^1].Subscription);
        Assert.All(months.Take(4), m => Assert.Equal(0m, m.Total));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(100, 24)]
    public async Task Monthly_ClampsMonthsRange(int requested, int expected)
    {
        // Arrange
        var user = await _t.AddUserAsync();

        // Act
        var months = await new SpendingService(_t.Db, _t.Clock).MonthlyAsync(user.Id, requested);

        // Assert
        Assert.Equal(expected, months.Count);
    }

    // ---------- Підписки Web Push ----------

    [Fact]
    public async Task Subscribe_SameEndpointTwice_UpdatesSingleRowAndMovesToNewUser()
    {
        // Arrange
        var a = await _t.AddUserAsync();
        var b = await _t.AddUserAsync("+380501112233");
        const string endpoint = "https://fcm.googleapis.com/fcm/send/abc";

        // Act
        await _push.SubscribeAsync(a.Id, endpoint, P256dh, Auth, "UA-1");
        await _push.SubscribeAsync(b.Id, endpoint, P256dh, Auth, "UA-2");

        // Assert
        var rows = await _t.NewContext().PushSubscriptions.ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal(b.Id, row.UserId);
        Assert.Equal("UA-2", row.UserAgent);
    }

    [Theory]
    [InlineData("http://insecure.example/push", true, true)]
    [InlineData("не-адреса", true, true)]
    [InlineData("https://push.example/x", false, true)]
    [InlineData("https://push.example/x", true, false)]
    public async Task Subscribe_InvalidData_Rejected(string endpoint, bool validKey, bool validAuth)
    {
        // Arrange
        var user = await _t.AddUserAsync();

        // Act
        var e = await Assert.ThrowsAsync<ValidationException>(() =>
            _push.SubscribeAsync(user.Id, endpoint, validKey ? P256dh : "AAAA", validAuth ? Auth : "short", null));

        // Assert
        Assert.Equal(ErrorCodes.InvalidPushSubscription, e.Code);
        Assert.False(await _t.Db.PushSubscriptions.AnyAsync());
    }

    [Fact]
    public async Task Unsubscribe_OnlyOwnSubscription()
    {
        // Arrange
        var a = await _t.AddUserAsync();
        var b = await _t.AddUserAsync("+380501112233");
        await _push.SubscribeAsync(a.Id, "https://push.example/a", P256dh, Auth, null);

        // Act
        var foreign = await _push.UnsubscribeAsync(b.Id, "https://push.example/a");
        var own = await _push.UnsubscribeAsync(a.Id, "https://push.example/a");

        // Assert
        Assert.False(foreign);
        Assert.True(own);
        Assert.Equal(0, await _push.CountAsync(a.Id));
    }

    [Fact]
    public async Task Subscribe_OverLimit_DropsOldest()
    {
        // Arrange
        var user = await _t.AddUserAsync();
        for (var i = 0; i < WebPushService.MaxPerUser; i++)
        {
            await _push.SubscribeAsync(user.Id, $"https://push.example/{i}", P256dh, Auth, null);
            _t.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        // Act
        await _push.SubscribeAsync(user.Id, "https://push.example/new", P256dh, Auth, null);

        // Assert
        Assert.Equal(WebPushService.MaxPerUser, await _push.CountAsync(user.Id));
        Assert.False(await _t.NewContext().PushSubscriptions.AnyAsync(s => s.Endpoint == "https://push.example/0"));
    }

    // ---------- Доставка ----------

    [Fact]
    public async Task Deliver_SendsToEverySubscription_RemovesGoneKeepsFailed()
    {
        // Arrange
        var user = await _t.AddUserAsync();
        foreach (var e in new[] { "https://push.example/ok", "https://push.example/gone", "https://push.example/fail" })
            await _push.SubscribeAsync(user.Id, e, P256dh, Auth, null);
        _client.Setup(c => c.SendAsync(It.IsAny<WebPushTarget>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WebPushTarget t, string _, CancellationToken _) => t.Endpoint switch
            {
                "https://push.example/gone" => WebPushStatus.Gone,
                "https://push.example/fail" => WebPushStatus.Failed,
                _ => WebPushStatus.Delivered,
            });

        // Act
        var delivered = await _push.DeliverAsync(new WebPushMessage(user.Id, "Заголовок", "Текст", "/Cabinet/Notifications", "bp-topup"));

        // Assert
        Assert.Equal(1, delivered);
        _client.Verify(c => c.SendAsync(It.IsAny<WebPushTarget>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        var left = await _t.NewContext().PushSubscriptions.OrderBy(s => s.Endpoint).ToListAsync();
        Assert.Equal(["https://push.example/fail", "https://push.example/ok"], left.Select(s => s.Endpoint));
        Assert.NotNull(left.Single(s => s.Endpoint.EndsWith("/ok")).LastSuccessAt);
    }

    [Fact]
    public async Task Deliver_PayloadContainsTitleBodyAndUrl()
    {
        // Arrange
        var user = await _t.AddUserAsync();
        await _push.SubscribeAsync(user.Id, "https://push.example/1", P256dh, Auth, null);
        string? sent = null;
        _client.Setup(c => c.SendAsync(It.IsAny<WebPushTarget>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((WebPushTarget _, string p, CancellationToken _) => sent = p).ReturnsAsync(WebPushStatus.Delivered);

        // Act
        await _push.DeliverAsync(new WebPushMessage(user.Id, "Рахунок поповнено", "+100 ₴", "/Cabinet/Notifications", "bp-topup"));

        // Assert
        using var json = JsonDocument.Parse(sent!);
        Assert.Equal("Рахунок поповнено", json.RootElement.GetProperty("title").GetString());
        Assert.Equal("+100 ₴", json.RootElement.GetProperty("body").GetString());
        Assert.Equal("/Cabinet/Notifications", json.RootElement.GetProperty("url").GetString());
    }

    [Fact]
    public async Task Deliver_NoSubscriptions_DoesNotCallClient()
    {
        // Arrange
        var user = await _t.AddUserAsync();

        // Act
        var delivered = await _push.DeliverAsync(new WebPushMessage(user.Id, "t", "b", "/", "x"));

        // Assert
        Assert.Equal(0, delivered);
        _client.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Notify_EnqueuesWebPushOnlyWhenPushEnabled(bool pushEnabled, int expected)
    {
        // Arrange
        var queue = new Mock<IWebPushQueue>();
        var service = new NotificationService(_t.Db, _t.Sender.Object, _t.Templates, _t.Clock, null, queue.Object);
        var user = await _t.AddUserAsync();
        user.PushEnabled = pushEnabled;

        // Act
        await service.NotifyAsync(user, NotificationTypes.TopUp, new Dictionary<string, object?> { ["amount"] = 100m, ["balance"] = 150m });

        // Assert
        queue.Verify(q => q.Enqueue(It.Is<WebPushMessage>(m => m.UserId == user.Id && m.Url == "/Cabinet/Notifications" && m.Title == "Рахунок поповнено")),
            Times.Exactly(expected));
    }

    [Fact]
    public async Task DeleteAccount_RemovesPushSubscriptions()
    {
        // Arrange
        var user = await _t.AddUserAsync();
        await _push.SubscribeAsync(user.Id, "https://push.example/1", P256dh, Auth, null);

        // Act
        await _t.Privacy.DeleteAccountAsync(user.Id, "Test12345", "ВИДАЛИТИ");

        // Assert
        Assert.False(await _t.NewContext().PushSubscriptions.AnyAsync());
    }

    // ---------- Шифрування aes128gcm (RFC 8291) і VAPID (RFC 8292) ----------

    [Fact]
    public void Encrypt_BrowserCanDecrypt_HeaderMatchesRfc8188()
    {
        // Arrange
        var auth = Base64Url.Decode(Auth);
        var uaPublic = Base64Url.Decode(P256dh);
        var message = Encoding.UTF8.GetBytes("{\"title\":\"Привіт\",\"body\":\"₴\"}");

        // Act
        var body = VapidWebPushClient.Encrypt(uaPublic, auth, message);

        // Assert — розшифровуємо так, як браузер (RFC 8291 §3.4, ключ отримувача Ua)
        var salt = body[..16];
        Assert.Equal(4096, (body[16] << 24) | (body[17] << 16) | (body[18] << 8) | body[19]);
        Assert.Equal(65, body[20]);
        var asPublic = body[21..86];
        using var server = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] },
        });
        var ecdh = Ua.DeriveRawSecretAgreement(server.PublicKey);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdh, 32, auth, [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic]);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());
        var record = body[86..];
        var plain = new byte[record.Length - 16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Decrypt(nonce, record[..^16], record[^16..], plain);
        Assert.Equal(0x02, plain[^1]);
        Assert.Equal(message, plain[..^1]);
    }

    [Fact]
    public void Encrypt_InvalidBrowserKey_Throws()
    {
        // Act + Assert
        Assert.Throws<ArgumentException>(() => VapidWebPushClient.Encrypt(new byte[10], new byte[16], [1]));
        Assert.Throws<ArgumentException>(() => VapidWebPushClient.Encrypt(Base64Url.Decode(P256dh), new byte[3], [1]));
    }

    [Fact]
    public void VapidJwt_SignedWithKeyPair_AudienceIsPushOrigin()
    {
        // Arrange
        var (pub, priv) = VapidKeyStore.Generate();
        var options = new WebPushOptions { VapidPublicKey = pub, VapidPrivateKey = priv, Subject = "mailto:ops@example.test" };
        var store = new VapidKeyStore(options, Mock.Of<IServiceScopeFactory>());
        var client = new VapidWebPushClient(store, options, new HttpClient(), _t.Clock);

        // Act
        var jwt = client.VapidJwt(new Uri("https://fcm.googleapis.com/fcm/send/abc?x=1"));

        // Assert
        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        var claims = JsonDocument.Parse(Base64Url.Decode(parts[1])).RootElement;
        Assert.Equal("https://fcm.googleapis.com", claims.GetProperty("aud").GetString());
        Assert.Equal("mailto:ops@example.test", claims.GetProperty("sub").GetString());
        Assert.Equal(_t.Clock.GetUtcNow().AddHours(12).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());
        var key = Base64Url.Decode(pub);
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[1..33], Y = key[33..65] } });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.Decode(parts[2]),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void VapidKeyStore_WithoutConfig_GeneratesOnceAndPersistsInDatabase()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddScoped(_ => _t.NewContext());
        using var sp = services.BuildServiceProvider();
        var scopes = sp.GetRequiredService<IServiceScopeFactory>();

        // Act
        var first = new VapidKeyStore(new WebPushOptions(), scopes).Keys;
        var second = new VapidKeyStore(new WebPushOptions(), scopes).Keys; // «після рестарту»

        // Assert
        Assert.Equal(first, second);
        Assert.Equal(65, Base64Url.Decode(first.Public).Length);
        Assert.Equal(32, Base64Url.Decode(first.Private).Length);
        Assert.Equal(2, _t.NewContext().Settings.Count(s => s.Key.StartsWith("push.vapid.")));
    }

    [Fact]
    public void Base64Url_RoundTripsWithoutPadding()
    {
        // Arrange
        var data = new byte[] { 0xfb, 0xff, 0xbf, 0x00, 0x01 };

        // Act
        var text = Base64Url.Encode(data);

        // Assert
        Assert.DoesNotContain("=", text);
        Assert.DoesNotContain("+", text);
        Assert.DoesNotContain("/", text);
        Assert.Equal(data, Base64Url.Decode(text));
        Assert.Throws<FormatException>(() => Base64Url.Decode("A"));
    }
}
