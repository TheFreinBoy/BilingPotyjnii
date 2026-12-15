# Простежуваність «Історія Jira — тест-кейси — автотести — результат» (завдання 7)

Прогін 15.12.2026: `dotnet test` — **184 пройдено, 0 не пройдено, 0 пропущено** (91 модульний, 11 mock/stub, 82 інтеграційні,
рахуючи кожен рядок `[InlineData]`). Покриття рядків 84.3 %.

| Історія Jira | Тест-кейси | Автотести (клас → методи) | Результат |
|---|---|---|---|
| **BILL-32** (US19) Ліміт трафіку — TDD | TC-01…TC-08 | `LimitPolicyTests` (8), `NotificationMockTests` (6) | ✅ 14/14 |
| BILL-6 (US3) Поповнення балансу | TC-09…TC-11 | `MoneyTests` (16), `ScenarioTests.TopUpByCard_…`, `TopUpInvoice_SameIdemKey_…`, `TerminalTopUp_ConfirmedTwice_…`, `RedeemPromo_SecondTime_…` | ✅ |
| BILL-17 (Bug) Подвійне зарахування callback | TC-12 | `GatewayCallback_DeliveredTwice_…`, `GatewayCallback_SameProviderTxOnOtherInvoice_…`, `DataLayerTests.UniqueExternalId_…` | ✅ |
| BILL-26 (US13) Повторна оплата після відмови | TC-13 | `GatewayDecline_ThenRetry_…`, `GatewayCallback_AmountMismatch_…` | ✅ |
| BILL-27 (US14) Валідація сум | TC-09, TC-10 | `MoneyTests`, `AdjustBalance_InvalidInput_Rejected` (3) | ✅ |
| BILL-28 (US15) Кешбек | TC-11, TC-14 | `BonusPolicyTests.CalculateAccrual_…` (4), `TopUpByCard_…` | ✅ |
| BILL-29 (US16) Обмін бонусів | TC-24 | `BonusPolicyTests.Allocate_…`, `ExchangeBonuses_Enough_…`, `ExchangeBonuses_NotEnough_…` | ✅ |
| BILL-30 (US17) Split Billing, докупка пакетів | TC-15…TC-17 | `SplitBillingTests` (10), `MutationGapTests.Split_…`, `PayFromBalance_…` (2), `ChargingRules_…` (2), `PurchaseAddon_…` (3) | ✅ |
| BILL-31 (US18) Тарифікація трафіку | TC-18, TC-19 | `TrafficRatingTests` (9), `MutationGapTests.Rate_…` (2), `RateUsage_BonusPackageBeforeTariffPackage_…`, `ImportCsv_…` (2) | ✅ |
| BILL-25 (US12) Підключення / зміна тарифу | TC-17, TC-20 | `ConnectTariff_RepeatedClicks_…`, `ChangeTariff_Immediately_…`, `ConnectSameActiveTariff_…`, `ConnectTariffForOtherCategory_…` | ✅ |
| BILL-10 (US7) Автопродовження | TC-21 | `PeriodEnd_AutoRenewWithFunds_…`, `PeriodEnd_AutoRenewWithoutFunds_…`, `PeriodEnd_ScheduledSwitch_…` | ✅ |
| BILL-9 (US6) Повернення коштів | TC-22, TC-23 | `PaymentGatewayStubTests` (4), `Refund_BonusAlreadySpent_…`, `Refund_SupportAboveCap_…` | ✅ |
| BILL-4 (US1), BILL-23 (US10) Вхід за кодом, реєстрація | TC-25, TC-26 | `AccountPoliciesTests` (27), `LoginWithCode_…` (4), `Register_…` (2), `ResetPassword_…` | ✅ |
| BILL-24 (US11) Профіль | — | `ServiceTests.Profile_…` (4) | ✅ |
| BILL-33 (US20) Рекомендації тарифів | — | `PriceAndExportTests.MonthlyCost_…` (3), `Rank_…`, `Recommendations_ReturnExactlyThree…`, `BetterTariffNotifications_…` (2), `UsageProfile_…` | ✅ |
| BILL-34 (US21) Картка абонента для підтримки | — | `SupportCard_…` (2) | ✅ |
| BILL-35, BILL-36 (US22–23) Звернення, ескалація | TC-27 | `Ticket_EscalateThenResolve_…`, `Ticket_SubscriberViewsOwnTicket_…` | ✅ |
| BILL-37, BILL-39 (US24, US26) Дашборд, коригування, аудит | — | `AdminDashboard_…`, `AdjustBalance_…` (5), `BlockSubscriber_…`, `Settings_Thresholds_…` | ✅ |
| BILL-41 (US28) Звіти та експорт | TC-28 | `ToCsv_…`, `ToXlsx_…`, `BuildReport_AllTypes_…` (4), `BuildReport_InvalidPeriod_…` | ✅ |
| BILL-45 Каркас, шар даних | — | `DataLayerTests` (6), `InfrastructureTests` (12), `AddBilling_ResolvesEveryService…` | ✅ |

**Лабораторні задачі в Jira** (BILL-46…BILL-51) ↔ артефакти: тест-дизайн → `docs/test-cases.md`, `docs/environment.md`;
TDD → `docs/tdd-log.md`; mock/stub → `docs/mock-vs-stub.md`; покриття і дефект → `docs/coverage.md`,
`docs/mutation-testing.md`, `docs/bug-report.md`; переносимість → `README.md`, `.github/workflows/tests.yml`.
