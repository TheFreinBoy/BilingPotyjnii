# Тест-кейси (лабораторна «Автоматизоване тестування ПЗ», завдання 1)

Джерело — критерії приймання «Дано / Коли / Тоді» історій із беклогу Jira (проєкт **BILL**) та специфікація
«Білінг АВПЗ» (FR 2.x, рис. 3.3.1–3.3.2). Тексти помилок — коди `ErrorCodes`, які UI перекладає на повідомлення.
Обрано 9 історій з обчисленнями або валідацією; **BILL-32 (US19, ліміт трафіку)** реалізовано за TDD.

## Таблиця тест-кейсів

| ID | Історія Jira | Передумова | Вхідні дані / дія | Очікуваний результат | Тип | Автотест |
|---|---|---|---|---|---|---|
| TC-01 | BILL-32 (US19) | Ліміт 1000 МБ | Використано 799.99 | Статус `Normal` | Граничний | `LimitPolicyTests.GetStatus_ReturnsStatusByBoundaries` |
| TC-02 | BILL-32 | Ліміт 1000 МБ | Використано 800 | Статус `Warning` | Граничний | те саме |
| TC-03 | BILL-32 | Ліміт 1000 МБ | Використано 1000 / 1000.01 | `Warning` / `Exceeded` | Граничний | те саме |
| TC-04 | BILL-32 | — | Ліміт 0 або −1; використано −1 | `ValidationException INVALID_LIMIT` | Негативний | `GetStatus_RejectsNonPositiveLimit`, `GetStatus_RejectsNegativeUsage` |
| TC-05 | BILL-32 | Ліміт 1000, пакет 5 ГБ | Сесія 850 МБ | Рівно одне SMS «Наближення до ліміту» з «85%» на номер абонента | Позитивний | `NotificationMockTests.RateUsage_WarningMessage_ContainsPhoneTitleAndPercent` |
| TC-06 | BILL-32 | Попередження вже надіслано цього місяця | Ще 50 МБ | Повторного SMS немає | Позитивний | `RateUsage_SecondWarningInSameMonth_NotSentAgain` |
| TC-07 | BILL-32 | Попередження надіслано в жовтні | 850 МБ у листопаді | SMS надсилається знову | Позитивний | `RateUsage_NextMonth_WarningSentAgain` |
| TC-08 | BILL-32 | Ліміт вичерпано | Ще 1 МБ (двічі) | Сесію відхилено `LIMIT_EXCEEDED`, SMS «Ліміт вичерпано» один раз | Негативний | `RateUsage_OverLimit_DeniedWithLimitExceededAndSingleAlert` |
| TC-09 | BILL-6 (US3), BILL-27 (US14) | — | Сума поповнення 0.01 / 100 000 | Сума прийнята | Граничний | `MoneyTests.ValidateAmount_ValidClass_Accepted` |
| TC-10 | BILL-6, BILL-27 | — | Сума 0 / −0.01 / 100 000.01 / 10.999 | `INVALID_AMOUNT`, рахунок не створюється | Негативний | `ValidateAmount_InvalidClass_Throws` |
| TC-11 | BILL-6, BILL-28 (US15) | Баланс 40, акція «5% від 100 грн» | Оплата карткою 100 грн, шлюз підтвердив | Баланс 140, кешбек 5 балів, рахунок `Paid` | Позитивний | `ScenarioTests.TopUpByCard_GatewaySuccess_BalanceIncreasedAndCashbackAccrued` |
| TC-12 | BILL-17 (Bug) | Callback уже оброблено | Той самий callback повторно | `Duplicate`, баланс змінився один раз, одна транзакція | Негативний | `GatewayCallback_DeliveredTwice_BalanceIncreasedOnce` |
| TC-13 | BILL-26 (US13) | Рахунок 100 грн | Відмова банку → повторна оплата успішна | Той самий рахунок, 2 спроби, 1 транзакція, SMS «Оплата неуспішна» один раз | Позитивний | `GatewayDecline_ThenRetry_SameInvoiceAndSingleSuccessfulTransaction` |
| TC-14 | BILL-28 (US15) | Акції 5% від 100 та 10% від 500 | Поповнення 99.99 / 100 / 499.99 / 500 | 0 / 5 / 25 / 50 балів | Граничний | `BonusPolicyTests.CalculateAccrual_ThresholdBoundaries_BestActivePromotion` |
| TC-15 | BILL-30 (US17) | Бонуси 20, баланс 100 | Списання 50 | 20 з бонусів, 30 з балансу | Позитивний | `SplitBillingTests.Split_BonusesNotEnough_RemainderFromMainBalance` |
| TC-16 | BILL-30 | Бонуси 20, баланс 10 | Списання 50 | Відмова, нічого не списано, нестача 20 | Негативний | `Split_InsufficientFunds_NothingChargedAndShortageReported` |
| TC-17 | BILL-30, BILL-25 (US12) | Баланс 200, промо-бонуси 20 | Оплата тарифу 150 з балансу | Транзакція: 20 бонусами + 130 грошима, баланс 70, тариф активний, 3 пакети | Позитивний | `ScenarioTests.PayFromBalance_SplitBonusThenMoney_ActivatesTariffWithPackages` |
| TC-18 | BILL-31 (US18) | Бонусний пакет 50 МБ, тарифний 100 МБ, ціна 0.05 грн/МБ | Сесія 200 МБ | Спершу бонусний, потім тарифний, 50 МБ за 2.50 грн | Позитивний | `RateUsage_BonusPackageBeforeTariffPackage_ThenMoney` |
| TC-19 | BILL-31 | Пакет 100 МБ, баланс 2.49 | Сесія 150 МБ (потрібно 2.50) | Відмова `INSUFFICIENT_FUNDS`, пакет не зачеплено | Граничний | `TrafficRatingTests.Rate_NotEnoughMoney_DeniedAndNothingDeducted` |
| TC-20 | BILL-25 (US12) | Тариф не підключено | Три натискання «Підключити» (2 ключі) | Один рахунок `Pending` | Негативний | `ConnectTariff_RepeatedClicks_SinglePendingInvoice` |
| TC-21 | BILL-10 (US7) | Автопродовження, баланс 10 < ціни 150 | Кінець періоду | Тариф архівовано, баланс не змінився, SMS «Не вдалося продовжити тариф» | Негативний | `PeriodEnd_AutoRenewWithoutFunds_ArchivedAndNotified` |
| TC-22 | BILL-9 (US6) | Поповнення карткою 200 + 10 бонусів | Провайдер відхилив рефанд | `REFUND_PROVIDER_FAILED`, баланс/бонуси/статус без змін, подія моніторингу | Негативний | `PaymentGatewayStubTests.Refund_ProviderRejects_ThrowsAndStateUnchanged` |
| TC-23 | BILL-9 | Частину бонусів з поповнення витрачено | Рефанд | `REFUND_BLOCKED_BONUS_SPENT`, шлюз не викликано | Негативний | `ScenarioTests.Refund_BonusAlreadySpent_BlockedAndNothingChanged` |
| TC-24 | BILL-29 (US16) | 99.99 балів, пропозиція «1 ГБ за 100» | Обмін | `INSUFFICIENT_BONUSES`, пакет не створено | Граничний | `ExchangeBonuses_NotEnough_RejectedAndNoPackage` |
| TC-25 | BILL-4 (US1), BILL-23 (US10) | Код надіслано | Невірний код 5 разів, потім правильний | Вхід заборонено (код погашено) | Негативний | `LoginWithCode_AfterMaxAttempts_EvenCorrectCodeRejected` |
| TC-26 | BILL-23 (US10) | Пороги 25/60 | Реєстрація, д. н. 01.09.2004 | Номер нормалізовано до E.164, категорія `Youth`, пароль хешовано | Позитивний | `Register_ValidCode_UserCreatedWithCategoryAndHashedPassword` |
| TC-27 | BILL-35, BILL-36 (US22–23) | Звернення від абонента | Ескалація → «Вирішено» | Рівень 2, сповіщення адміну, SMS абоненту «Звернення вирішено», ≥3 записи аудиту | Позитивний | `Ticket_EscalateThenResolve_AdminAlertedSubscriberNotified` |
| TC-28 | BILL-41 (US28) | Звіт з `;` та `"` у тексті | Експорт CSV | UTF-8 BOM, поля з `;`/`"` у лапках | Граничний | `PriceAndExportTests.ToCsv_StartsWithBomAndEscapesSeparators` |

Разом 28 тест-кейсів: 11 позитивних, 10 негативних, 7 граничних (деякі TC покриваються кількома варіантами `[InlineData]`).

## Класи еквівалентності та граничні значення

### Параметр 1 — сума поповнення / коригування (`Money.ValidateAmount`, FR 2.3)

| Клас | Діапазон | Граничні значення | Результат | Автотест |
|---|---|---|---|---|
| Недійсний: нуль і від'ємні | amount ≤ 0 | −0.01; 0 | `INVALID_AMOUNT` | `MoneyTests.ValidateAmount_InvalidClass_Throws` |
| Дійсний | 0.01 … 100 000 | 0.01; 100 000 | Прийнято | `ValidateAmount_ValidClass_Accepted` |
| Недійсний: завелика | > 100 000 | 100 000.01 | `INVALID_AMOUNT` | `ValidateAmount_InvalidClass_Throws` |
| Недійсний: формат | > 2 знаків після коми | 10.999 | `INVALID_AMOUNT` | те саме |
| Недійсний: не число | «abc», «», null, «NaN» | — | `ValidationException` | `Parse_NotANumber_Throws` |

### Параметр 2 — використаний трафік відносно ліміту (`LimitPolicy.GetStatus`, BILL-32)

| Клас | Діапазон (ліміт L = 1000 МБ) | Граничні значення | Результат |
|---|---|---|---|
| Недійсний ліміт | L ≤ 0 | 0; −1 | `INVALID_LIMIT` |
| Недійсне використання | used < 0 | −1 | `INVALID_LIMIT` |
| Normal | 0 ≤ used < 0.8·L | 0; 799.99 | `Normal` |
| Warning | 0.8·L ≤ used ≤ L | 800; 1000 | `Warning` |
| Exceeded | used > L | 1000.01 | `Exceeded` |

### Параметр 3 — сума поповнення для кешбеку (`BonusPolicy.CalculateAccrual`, BILL-28)

| Клас | Діапазон | Граничні значення | Бали |
|---|---|---|---|
| Без акції | < 100 | 99.99 | 0 |
| Акція 5 % | 100 … 499.99 | 100; 499.99 | 5; 25 |
| Акція 10 % (найвигідніша) | ≥ 500 | 500 | 50 |

### Параметр 4 — вік абонента (`CategoryPolicy.Determine`, пороги 25 / 60)

| Клас | Вік | Граничні значення | Категорія |
|---|---|---|---|
| Молодіжна | ≤ 25 | рівно 25 | `Youth` |
| Стандартна | 26 … 59 | 26; 59 (д. н. завтра) | `Standard` |
| Пенсійна | ≥ 60 | рівно 60 | `Senior` |
| Невідомий вік | дату не вказано | — | `Standard` |
