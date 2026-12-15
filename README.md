# Білінг Потужний — навчальний білінг мобільного оператора

Веб-застосунок білінгу: кабінет абонента (баланс, поповнення, тарифи, пакети, бонуси, ліміт трафіку, звернення),
панель підтримки та консоль адміністратора. Специфікація — «Білінг АВПЗ», беклог — Jira, проєкт **BILL**.

| Шар | Проєкт | Що всередині |
|---|---|---|
| Бізнес-логіка | `src/Billing.Core` | 9 пакетів: Accounts, Tariffs, Billing (Split Billing, тарифікація, ліміт), Recommendations, Payments, Bonuses, Notifications, Support, Administration |
| Зберігання даних | `src/Billing.Infrastructure` | EF Core 10 + SQLite, сідер демо-даних, адаптери SMS-шлюзу та платіжного шлюзу (симулятори) |
| Представлення | `src/Billing.Web` | ASP.NET Core Razor Pages, REST API, Swagger, локалізація UA/EN |
| Тести | `tests/Billing.Tests` | xUnit + Moq + SQLite in-memory: модульні, mock/stub, інтеграційні |

## Вимоги

- **.NET SDK 10.0.201** або новіший 10.0.2xx (закріплено в `global.json`). Перевірка: `dotnet --version`.
- Git. IDE не потрібна: усе нижче виконується з командного рядка (Rider / Visual Studio / VS Code — за бажанням).

## Запуск застосунку

```bash
dotnet run --project src/Billing.Web
# http://localhost:5213 · Swagger: /swagger · симулятор пошти та SMS: /Dev/Sms
```

База `billing.db` створюється й наповнюється демо-даними при першому запуску.
Демо-входи — у `src/Billing.Infrastructure/Data/DbSeeder.cs` (константи `DemoPhone`, `AdminPhone`, `SupportPhone`).
Реєстрація — за номером (код в SMS) або через e-mail (код у листі; номер телефону обов'язковий).
Увійти можна за номером телефону або e-mail — паролем чи одноразовим кодом. Демо-абонент має e-mail `olena@example.test`.
Після зміни схеми БД (наприклад, нового індексу) видаліть `src/Billing.Web/billing.db` — база перестворюється з демо-даними.
Тестова картка для оплати: `4242 4242 4242 4242` (успіх), `4000 0000 0000 0002` (відмова).

Демо-тарифи (за 30 днів, трохи дешевше за ринкові пакети): Базовий 160 ₴ · Сеньйор 170 ₴ (60+) · Молодіжний 220 ₴ (до 25) ·
Розмовляй 290 ₴ · Смарт 100 320 ₴ · Контракт 40 390 ₴ (лише контракт) · Безлім Інтернет 490 ₴. Фільтр «Бюджетні» — до 200 ₴.
Поза пакетом: ≈20 ₴/ГБ, 0.80 ₴/хв, 0.50 ₴/SMS, роумінг ≈150 ₴/ГБ.

- **Ліміти трафіку** — місячний і добовий (Кабінет → Пакети; адміністратор — «Абоненти»). Попередження 80 % — раз на місяць / раз на добу.
- **Передплата / контракт** — контрактний абонент (`DbSeeder.PostpaidPhone`) може піти в мінус до кредитного ліміту; є тарифи лише для контракту.
- **Push-сповіщення** — «Сповіщення» → канали SMS/Push і кнопка «Увімкнути push у браузері»; браузер опитує `GET /api/me/notifications` кожні 15 с.
- **Криптовалюта (симуляція)** — «Баланс» → канал «Криптовалюта» (USDT TRC-20 / BTC / ETH): курс фіксується на 15 хв, сторінка `/gateway/crypto/{id}`
  з демо-адресою `SIM-…` і кнопкою «Симулювати надходження»; рахунок зараховується в гривні, повторний callback ігнорується.
  Підписаний callback: `POST /api/payments/crypto/callback`. Демо-курси — «Правила» в адмінці.
- **Регіони** — регіон абонента (профіль, «Абоненти») і звіт «Доходи за регіонами» в «Звітах».

## Тести

Однакові команди для всіх ОС; відрізняється лише встановлення SDK.

| Дія | Windows (PowerShell) | Linux / macOS (bash, zsh) |
|---|---|---|
| Встановити SDK | `winget install Microsoft.DotNet.SDK.10` | Linux: `sudo apt-get install -y dotnet-sdk-10.0` або [dotnet-install.sh](https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script); macOS: `brew install --cask dotnet-sdk` |
| Перевірити версію | `dotnet --version` | `dotnet --version` |
| Відновити інструменти | `dotnet tool restore` | `dotnet tool restore` |
| **Запустити всі тести** | `dotnet test` | `dotnet test` |
| Один тест за назвою | `dotnet test --filter "FullyQualifiedName~LimitPolicyTests"` | те саме |
| Лише модульні | `dotnet test --filter "FullyQualifiedName~Billing.Tests.Unit"` | те саме |
| Кирилиця у виводі | `[Console]::OutputEncoding = [Text.Encoding]::UTF8` | зазвичай не потрібно |

### Покриття коду

```bash
dotnet tool restore
dotnet test --collect:"XPlat Code Coverage" --results-directory TestResults
dotnet reportgenerator -reports:"TestResults/*/coverage.cobertura.xml" -targetdir:coverage-report -reporttypes:"Html;TextSummary"
```

Відкрити `coverage-report/index.html` (Windows: `start coverage-report/index.html`, macOS: `open …`, Linux: `xdg-open …`).
Поточний результат: **84.3 % рядків**, 62.8 % гілок — див. `docs/coverage.md`.

### Контейнер (будь-яка ОС з Docker)

```bash
docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test
```

(PowerShell: `-v "${PWD}:/src"`.)

### CI

`.github/workflows/tests.yml` запускає тести з покриттям на **Ubuntu, Windows і macOS** на кожен push у `main`
і на кожен pull request; HTML-звіт покриття — в артефактах прогону.

## Продуктивність і доступність (NFR)

Вимірювання NFR-P-1, NFR-P-2, NFR-P-4 та аудит WCAG 2.1 AA описано в [`docs/nfr-measurements.md`](docs/nfr-measurements.md):

- кабінет — 28.6 КіБ мережею (Brotli), LCP ≈ 0.23 с;
- тарифікація — p95 ≤ 175 мс при 100 паралельних запитах;
- 10 000 сесій із кліком раз на 10 с — p95 77 мс без помилок.

Генератор навантаження — `tools/LoadTest`.

## Звіти

Адмін → «Звіти»: попередній перегляд (перші 50 рядків) і експорт у **CSV**, **XLSX** або **PDF** (NFR-P-3, Spec #25). Кожен експорт пишеться в аудит (`report.exported`, формат і період). Картку абонента в панелі підтримки теж можна завантажити як PDF (кнопка «PDF» поруч із CSV і «Друк»).

- PDF формує `QuestPdfRenderer` (Infrastructure, порт `IPdfRenderer` у Core) на бібліотеці QuestPDF (Community License).
- Формат: альбомна A4, заголовок і період, час формування (Київ), рядок заголовків таблиці повторюється на кожній сторінці, нумерація «Сторінка N / M».
- Шрифт Lato вбудований у пакет QuestPDF і має кирилицю, тож результат однаковий на Windows, Linux і macOS, системні шрифти не потрібні.
- Ім'я файлу: `report-{тип}-{yyyyMMdd}.pdf`.
- Швидкодія: таблиця на 20 000 рядків (4 колонки, кирилиця) рендериться приблизно за 4,5 с, це 741 сторінка і 3,5 МБ (Windows 11, .NET 10, після прогріву). За лінійною оцінкою 100 000 рядків — близько 22 с (окремо не замірялося). Повторити замір: `PDF_BENCH=1 dotnet test --filter Render_20kRows_Timing`.

## Оплата через LiqPay (sandbox)

За замовчуванням оплата карткою, Google Pay та Apple Pay йде через вбудований симулятор шлюзу
(`/gateway/checkout`). Якщо задати провайдера LiqPay і ключі, ці платежі проходять через справжній
LiqPay у тестовому режимі (`sandbox=1`, гроші не списуються):

1. Зареєструйте мерчанта на [liqpay.ua](https://www.liqpay.ua) (це робить власник проєкту, не застосунок).
   У бізнес-кабінеті → «Налаштування API» → тестові ключі: `sandbox_…` public і private key.
2. Задайте змінні середовища (на сервері — у `/etc/potuzhniy.env`, локально — `dotnet user-secrets`).
   Ключі **не** зберігаються в `appsettings.json` і в репозиторії, приватний ключ ніде не логується.

   ```ini
   Payments__Provider=LiqPay
   LiqPay__PublicKey=sandbox_i0000000000
   LiqPay__PrivateKey=sandbox_xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
   LiqPay__Sandbox=true
   LiqPay__PublicBaseUrl=https://potuzhniy.com
   ```

   Після зміни: `systemctl restart potuzhniy`.
3. Callback (server_url) передається в кожному платежі автоматично:
   `https://potuzhniy.com/api/payments/liqpay/callback` (POST, поля `data` і `signature`).
   Абонент повертається на `/gateway/liqpayresult/{id}`; якщо callback ще не дійшов (наприклад,
   сайт на `localhost` недосяжний для LiqPay), сторінка сама перевіряє статус запитом `action=status`.

Як це працює:
- `data = base64(JSON)`, `signature = base64(sha1(private_key + data + private_key))`; підпис callback-у
  перевіряється в постійному часі.
- Статуси `success`/`sandbox` — оплачено, `failure`/`error`/`reversed` — відмова, решта
  (`processing`, `wait_secure`, `3ds_verify` …) — очікування без змін балансу.
- Зарахування йде тим самим ідемпотентним шляхом, що й для симулятора: повторний callback не
  зараховується вдруге, сума й валюта (UAH) мають збігатися з інвойсом, callback за скасованим
  рахунком відхиляється й потрапляє в аудит.
- Повернення коштів для платежів LiqPay (ідентифікатор `LP-…`) іде через `action=refund`;
  каскадне скасування бонусів працює як і раніше. Старі платежі симулятора повертаються симулятором.
- Якщо `Payments__Provider=LiqPay`, але ключів немає, працює симулятор, а в «Адмін → Моніторинг»
  з'являється попередження.

Тестові картки LiqPay sandbox: `4242 4242 4242 4242` — успішна оплата, `4000 0000 0000 0002` — відмова
(будь-який майбутній строк дії, будь-який CVV). Перевірте актуальний список у документації LiqPay.

## Версії інструментів

| Інструмент | Версія | Де зафіксовано |
|---|---|---|
| .NET SDK | 10.0.201 | `global.json` |
| xUnit / runner / Test SDK | 2.9.3 / 3.1.4 / 17.14.1 | `tests/Billing.Tests/Billing.Tests.csproj` |
| Moq | 4.21.0 | те саме |
| EF Core SQLite | 10.0.16 | `src/Billing.Infrastructure/*.csproj`, тестовий проєкт |
| coverlet.collector | 6.0.4 | тестовий проєкт |
| ReportGenerator | 5.6.3 | `.config/dotnet-tools.json` |

## Відтворюваність

- Тести не залежать від дати (`FakeClock`), часового поясу (дати в UTC), мови ОС і регіональних налаштувань
  (`InvariantCulture`; тест підпису шлюзу явно перевіряє культуру `uk-UA`), мережі, портів і порядку запуску
  (окрема SQLite `:memory:` на кожен тест, звільняється в `Dispose`).
- Жодних абсолютних шляхів у тестах. `.gitattributes`: `* text=auto`, LF для коду. Файли — UTF-8.
- Деталі: `docs/environment.md`.

## Документація лабораторної «Автоматизоване тестування ПЗ»

| Завдання | Документ |
|---|---|
| 1. Середовище, тест-дизайн | [`docs/environment.md`](docs/environment.md), [`docs/test-cases.md`](docs/test-cases.md) |
| 2. TDD (BILL-32) | [`docs/tdd-log.md`](docs/tdd-log.md) |
| 3. Mock і stub | [`docs/mock-vs-stub.md`](docs/mock-vs-stub.md) |
| 4. Інтеграційні тести | `tests/Billing.Tests/Integration/` |
| 5. Покриття, мутації, дефект | [`docs/coverage.md`](docs/coverage.md), [`docs/mutation-testing.md`](docs/mutation-testing.md), [`docs/bug-report.md`](docs/bug-report.md) |
| 6. Переносимість | цей README, [`.github/workflows/tests.yml`](.github/workflows/tests.yml) |
| 7. Простежуваність, ретроспектива | [`docs/traceability.md`](docs/traceability.md), [`docs/retrospective.md`](docs/retrospective.md) |

Структура тестів:

```
tests/Billing.Tests/
  Support/      FakeClock, TestDb (SQLite :memory: + усі сервіси, Mock<INotificationSender>, Mock<IPaymentGateway>)
  Unit/         чисті функції: LimitPolicy (TDD), SplitBilling, TrafficRating, BonusPolicy, Money, політики акаунта, ціни, експорт
  Mocks/        mock SMS-шлюзу, stub/mock платіжного шлюзу
  Integration/  шар даних, наскрізні сценарії, адаптери, сідер, DI
```
