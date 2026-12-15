# Mock і stub на прикладах проєкту (завдання 3)

Зовнішні залежності передаються в сервіси **через конструктор** (DI), тому в тестах їх можна підмінити:

```csharp
public sealed class NotificationService(IBillingDb db, INotificationSender sender, NotificationTemplates t, TimeProvider clock)
public sealed class PaymentService(IBillingDb db, IPaymentGateway gateway, /* … */ TimeProvider clock)
```

У застосунку це `OutboxNotificationSender` (SMS-шлюз-симулятор) і `SimulatedPaymentGateway`; у тестах —
`Mock<INotificationSender>` і `Mock<IPaymentGateway>` з Moq, зібрані у фікстурі `tests/Billing.Tests/Support/TestDb.cs`.

| Дублер | Де в проєкті | Що перевіряє тест |
|---|---|---|
| **Mock** | `Mock<INotificationSender>` у `NotificationMockTests` | **Взаємодію**: чи викликано `SendAsync`, скільки разів, з якими аргументами |
| **Stub** | `Mock<IPaymentGateway>` з `.Setup(...).ReturnsAsync(new GatewayRefundResult(false, …))` у `PaymentGatewayStubTests` | **Результат і стан** системи після заздалегідь заданої відповіді залежності |
| **Fake** | SQLite `:memory:` замість файлової БД; `FakeClock : TimeProvider` | Спрощена, але робоча реалізація |
| **Dummy** | `NullLogger<OutboxNotificationSender>.Instance` | Передається лише для заповнення параметра |

## Mock: перевіряємо, що і як викликано

```csharp
[Fact]
public async Task RateUsage_WarningMessage_ContainsPhoneTitleAndPercent()
{
    await ArrangeSubscriberWithLimitAsync();            // ліміт 1000 МБ, пакет 5 ГБ

    await UseAsync(850);                                // 85 % ліміту

    _t.Sender.Verify(s => s.SendAsync(
        It.Is<OutgoingMessage>(m => m.Recipient == Phone && m.Channel == NotificationChannel.Sms
                                    && m.Title == "Наближення до ліміту" && m.Body.Contains("85%")),
        It.IsAny<CancellationToken>()), Times.Once);    // рівно один раз, з такими аргументами
}
```

Інші mock-перевірки: `Times.Once` (`RateUsage_Crossing80Percent_SendsWarningExactlyOnce`),
`Times.Never` (`RateUsage_BelowThreshold_NoNotification`, `RateUsage_SecondWarningInSameMonth_NotSentAgain`),
аргументи шлюзу (`Refund_ProviderAccepts_CallsGatewayOnceWithProviderTxAndAmount`,
`StartGatewayPayment_PassesInvoiceAmountChannelAndIdemKey`), відсутність виклику шлюзу для термінала
(`Refund_TerminalTopUp_GatewayNotCalled`).

## Stub: задаємо відповідь залежності й перевіряємо стан

```csharp
[Fact]
public async Task Refund_ProviderRejects_ThrowsAndStateUnchanged()
{
    var (user, tx, _) = await ArrangeCardTopUpAsync();  // поповнення 200 грн + 10 бонусів
    _t.Gateway.Setup(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new GatewayRefundResult(false, null, "provider down"));   // stub: провайдер відмовляє

    var ex = await Assert.ThrowsAsync<BillingException>(() => _t.Payments.RefundAsync(tx.Id, "тест", _admin));

    Assert.Equal(ErrorCodes.RefundProviderFailed, ex.Code);
    // стан у БД не змінився: баланс, бонуси, статус транзакції; є подія моніторингу
}
```

Тут не важливо, **як** викликано шлюз — важливо, що система правильно відреагувала на помилку провайдера.

## Різниця

- **Stub** відповідає на питання «що поверне залежність?». Тест перевіряє *результат* коду, що тестується.
  Якщо змінити внутрішню реалізацію (наприклад, викликати шлюз двічі), тест зі stub лишиться зеленим.
- **Mock** відповідає на питання «чи правильно ми звернулися до залежності?». Тест перевіряє *взаємодію*.
  Для сповіщень це єдиний спосіб: SMS — побічний ефект, який не залишає стану в нашій системі.
- В одному об'єкті Moq можуть поєднуватись обидві ролі: у `TestDb` `Gateway` налаштовано як stub за
  замовчуванням (успіх), а окремі тести додатково викликають `Verify` — тобто використовують його як mock.
