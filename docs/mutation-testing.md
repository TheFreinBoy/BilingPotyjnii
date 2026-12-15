# Ручна «мутаційна» перевірка (завдання 5)

**Методика.** Мутації вносилися не в робочу копію, а в окрему копію репозиторію (скрипт із `sed`: одна заміна —
один мутант), після кожної — повний `dotnet test`, потім файл відновлювався. Мутант **убитий**, якщо впав хоча б
один тест. Робочий `src/` не змінювався (`git status src` — чисто).

## Прогін 1 — 17 мутантів: 13 убито, 4 вижили

| ID | Файл | Мутація | Результат | Який тест убив |
|---|---|---|---|---|
| M01 | LimitPolicy.cs | `used > limit` → `>=` (межа 100 %) | ✅ убито | `GetStatus_ReturnsStatusByBoundaries(1000, 1000, Warning)`, `RateUsage_OverLimit_…` |
| M02 | LimitPolicy.cs | `used >= 0.8·limit` → `>` | ✅ убито | `GetStatus_…(800, 1000, Warning)`, `RateUsage_Crossing80Percent_SendsWarningExactlyOnce` |
| M03 | LimitPolicy.cs | поріг `0.8` → `0.9` | ✅ убито | 3 тести (модульний + 2 mock) |
| M04 | LimitPolicy.cs | `limit <= 0` → `< 0` | ✅ убито | `GetStatus_RejectsNonPositiveLimit(0)` |
| M05 | SplitBilling.cs | порядок списання навпаки | ✅ убито | `Split_BonusesCoverCost_…`, `Split_BonusesNotEnough_…` |
| M06 | SplitBilling.cs | не обрізати від'ємні бонуси `Math.Max(b, 0)` → `b` | ❌ **вижив** | — |
| M07 | BonusPolicy.cs | `topUp >= MinTopUp` → `>` | ✅ убито | `CalculateAccrual_…(100)`, `(500)`, сценарій поповнення |
| M08 | BonusPolicy.cs | FIFO → LIFO за терміном | ✅ убито | `Allocate_SeveralEntries_NearestExpiryFirst` |
| M09 | BonusPolicy.cs | `CanCancel` завжди `true` | ✅ убито | `CanCancel_PartiallySpentEntry_False`, `Refund_BonusAlreadySpent_…` |
| M10 | Money.cs | `amount > max` → `>=` | ✅ убито | `ValidateAmount_ValidClass_Accepted(100000)` |
| M11 | TrafficRating.cs | пакет із `ExpiresAt == now` вважається дійсним | ❌ **вижив** | — |
| M12 | TrafficRating.cs | `cost > mainAvailable` → `>=` | ❌ **вижив** | — |
| M13 | TrafficRating.cs | бонусні/платні пакети переплутано | ✅ убито | 3 тести, включно зі сценарієм сідера |
| M14 | Policies.cs (CategoryPolicy) | `age <= youthMax` → `<` | ✅ убито | `CategoryDetermine_AgeBoundaries(рівно 25)` |
| M15 | PriceCalculator.cs | `DataBlocked` ніколи не спрацьовує | ✅ убито | `MonthlyCost_OverageWithoutPrice_DataBlocked`, `Rank_…` |
| M16 | PaymentService.cs | вимкнено перевірку `ExternalId` у callback (регрес BILL-17) | ❌ **вижив** | — |
| M17 | PaymentService.cs | рефанд без перевірки витрачених бонусів | ✅ убито | `Refund_BonusAlreadySpent_BlockedAndNothingChanged` |

### Чому вижили і що додано

| ID | Причина | Новий тест |
|---|---|---|
| M06 | Жоден тест не подавав від'ємний залишок бонусів | `MutationGapTests.Split_NegativeBonusBalance_TreatedAsZero` |
| M11 | Граничне значення «спливає рівно зараз» не перевірялося (були лише −1 і +2 дні) | `Rate_PackageExpiringExactlyNow_NotUsed` |
| M12 | Перевірялись 10 грн і 2.49 грн, але не рівно 2.50 | `Rate_MoneyExactlyEnoughForOverflow_Allowed` |
| M16 | Повторний callback тієї ж **спроби** відсікає `attempt.Status`; ніхто не перевіряв той самий `ProviderTxId` на **іншій** спробі. Без перевірки баланс усе одно не дублюється (унікальний індекс БД), але дубль не потрапляє в аудит | `ReplayedProviderTransactionTests.GatewayCallback_SameProviderTxOnOtherInvoice_DuplicateAuditedAndBalanceOnce` |

## Прогін 2 — ті самі 4 мутанти: 4 з 4 убито

Підсумок: **17 / 17 мутантів убито (100 %)** після доповнення набору чотирма тестами. Висновок: покриття
рядків до доповнення вже було 84 %, і саме ці рядки виконувались — але без перевірки граничних значень.
Покриття показує, що код виконано, а мутації показують, чи тести перевіряють результат.
