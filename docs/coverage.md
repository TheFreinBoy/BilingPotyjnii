# Покриття коду (завдання 5)

Інструменти: **coverlet.collector 6.0.4** (збирання, формат Cobertura) + **ReportGenerator 5.6.3** (HTML-звіт).

```bash
dotnet tool restore
dotnet test --collect:"XPlat Code Coverage" --results-directory TestResults
dotnet reportgenerator -reports:"TestResults/*/coverage.cobertura.xml" -targetdir:coverage-report -reporttypes:"Html;TextSummary"
# відкрити coverage-report/index.html
```

`TestResults/` та `coverage-report/` — у `.gitignore`; у CI HTML-звіт публікується як артефакт `coverage-report-ubuntu-latest`.

## Результат (15.12.2026, 184 тести, коміт 7049b64 + тести цієї роботи)

| Збірка | Рядки | Примітка |
|---|---|---|
| **Разом** | **84.3 %** (2359 з 2798) | гілки 62.8 % (748 з 1190), методи 86.1 % |
| Billing.Core | 82.0 % | бізнес-логіка |
| Billing.Infrastructure | 100 % | DbContext, сідер, адаптери, DI |

Billing.Web (Razor Pages, контролери) у вимірювання не входить: тестовий проєкт посилається лише на Core та
Infrastructure, а UI-рівень перевіряється вручну та smoke-тестом застосунку. Чисті функції — 100 %:

| Клас | Рядки | Клас | Рядки |
|---|---|---|---|
| SplitBilling | 100 % | TrafficRating | 100 % |
| BonusPolicy | 100 % | PriceCalculator | 100 % |
| CategoryPolicy | 100 % | SimulatedPaymentGateway | 100 % |
| LedgerService | 95.6 % | LimitPolicy | 91.6 % |
| Money | 90.9 % | BonusService | 88.2 % |

## Що лишилося непокритим і чому

| Місце | Непокрито рядків | Причина |
|---|---|---|
| `AdminService` (CRUD акцій і промокодів, `AuditAsync` з фільтрами) | ~90 | Тонкі обгортки «валідація → Add → аудит → Save» над EF; основна логіка (звіти, дашборд, блокування) покрита. Наступний кандидат на тести. |
| `SupportService.SearchAsync`, FAQ | ~50 | Пошук за підрядком у EF-запиті; ризик низький, перевіряється в UI. |
| `TariffService.CreateAsync`, `SetAutoRenewAsync` | ~48 | Адмінське CRUD тарифу; валідацію `TariffService.Validate` і `UpdateAsync` покрито. |
| `PaymentService.ApplyPaidInvoiceAsync` — гілки оплати тарифу карткою та `ExternalPayment` | 28 | Сценарій «оплата тарифу карткою» дублює протестовану оплату з балансу; гілки відрізняються лише типом транзакції. |
| `BillingService.RateUsageAsync` — Voice/SMS/Roaming без тарифу | 24 | Протестовано Data; інші типи йдуть тим самим кодом з іншим `PackageKind`. |
| `MonitoringService.RaiseAsync` — розсилка адміністраторам | 20 | Покрито запис події; розсилку кільком адміністраторам не перевірено. |
| `catch (DbUpdateException)` у `HandleGatewayResultAsync` | ~6 | Гонка двох паралельних callback — на SQLite in-memory в одному з'єднанні не відтворюється детерміновано. |

**Гілки (62.8 %)** нижчі за рядки через `?.`, `??`, `switch`-вирази з локалізованими назвами (`ChannelName`,
`KindName`) та захисні перевірки `?? throw NotFoundException`, яких кожна має «гілку-помилку». 100 % покриття не
є метою: важливіше, що всі граничні значення й негативні сценарії з `docs/test-cases.md` перевірені, а мутаційна
перевірка (`docs/mutation-testing.md`) показала, що тести справді ловлять зміни в цих місцях.
