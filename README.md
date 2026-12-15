# Білінг Потужний

Білінгова система мобільного оператора з бонусною програмою: кабінет абонента, панель підтримки та консоль адміністратора.

Сайт: https://potuzhniy.com

## Стек

.NET 10, ASP.NET Core Razor Pages, EF Core + SQLite, xUnit + Moq.

```
src/Billing.Core            бізнес-логіка
src/Billing.Infrastructure  база даних, шлюзи оплати й SMS
src/Billing.Web             сайт і REST API
tests/Billing.Tests         тести
```

## Запуск

Потрібен .NET SDK 10.

```bash
dotnet run --project src/Billing.Web
```

Сайт відкриється на http://localhost:5213. База з демо-даними створюється сама.

- Коди з SMS і листів: `/Dev/Sms`
- Swagger: `/swagger`
- Демо-логіни: `src/Billing.Infrastructure/Data/DbSeeder.cs`
- Тестова картка: `4242 4242 4242 4242` (успіх), `4000 0000 0000 0002` (відмова)

## Тести

```bash
dotnet test
```

Покриття коду:

```bash
dotnet tool restore
dotnet test --collect:"XPlat Code Coverage" --results-directory TestResults
dotnet reportgenerator -reports:"TestResults/*/coverage.cobertura.xml" -targetdir:coverage-report -reporttypes:Html
```

CI запускає тести на Windows, Linux і macOS після кожного push.

## LiqPay

За замовчуванням оплата йде через вбудований симулятор. Щоб підключити LiqPay у тестовому режимі, задайте змінні середовища:

```ini
Payments__Provider=LiqPay
LiqPay__PublicKey=sandbox_...
LiqPay__PrivateKey=sandbox_...
LiqPay__PublicBaseUrl=https://potuzhniy.com
```

Не зберігайте ключі в репозиторії.
