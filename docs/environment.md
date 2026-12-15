# Середовище тестування (лабораторна «Автоматизоване тестування ПЗ», завдання 1, 6)

## Основне середовище (зафіксовано 15.12.2026)

| Компонент | Версія |
|---|---|
| ОС | Windows 11 Pro 10.0.26300 (win-x64), регіональні налаштування ru/uk (десяткова кома) |
| .NET SDK | 10.0.201 (закріплено в `global.json`, `rollForward: latestFeature`) |
| Мова | C# 14, `net10.0`, `Nullable=enable` |
| Фреймворк тестів | xUnit 2.9.3, xunit.runner.visualstudio 3.1.4, Microsoft.NET.Test.Sdk 17.14.1 |
| Mock / stub | Moq 4.21.0 |
| Fake БД | SQLite у пам'яті (`Data Source=:memory:`), Microsoft.EntityFrameworkCore.Sqlite 10.0.16 |
| Покриття | coverlet.collector 6.0.4 + ReportGenerator 5.6.3 (локальний інструмент `.config/dotnet-tools.json`) |
| IDE | JetBrains Rider (запуск з IDE — лише для зручності; усі кроки виконуються з командного рядка) |
| Git | 2.56.1 |

Версії всіх пакетів зафіксовано в `tests/Billing.Tests/Billing.Tests.csproj` та `src/*/*.csproj`,
версію SDK — у `global.json`, версію ReportGenerator — у `.config/dotnet-tools.json`.

## Друга ОС / контейнер

| Варіант | Як запустити | Статус |
|---|---|---|
| GitHub Actions: `ubuntu-latest`, `windows-latest`, `macos-latest` | `.github/workflows/tests.yml`, запускається на кожен push і pull request | налаштовано; результат з'явиться після першого push |
| Docker (Linux) | `docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test` | команда в README; виконати на машині з запущеним Docker |

Скриншот та версії інструментів з другої ОС додаються до звіту після першого запуску workflow
(вкладка **Actions** репозиторію, job `test (ubuntu-latest)`).

## Що зроблено для відтворюваності

| Ризик | Рішення |
|---|---|
| Поточна дата / часовий пояс | Увесь код отримує `TimeProvider` через конструктор; тести використовують `FakeClock` з фіксованою датою 15.10.2026 12:00 UTC. Дати в БД — завжди UTC. |
| Регіональні налаштування (кома/крапка) | Числа в тестах розбираються з `CultureInfo.InvariantCulture`; `Money.Parse` приймає і кому, і крапку. Тести проходять на машині з культурою `ru-RU` (кома). Тест `Gateway_CheckoutSignature_*` явно перемикає культуру — так знайдено BUG-01. |
| Мережа, порти, запущені служби | Жодних: зовнішні залежності (SMS-шлюз, платіжний шлюз) замінені Moq; БД — SQLite у пам'яті на кожен тест. |
| Порядок запуску | Кожен тестовий клас створює свою `TestDb` у конструкторі та звільняє її в `Dispose()` — xUnit створює новий екземпляр класу на кожен тест. |
| Шляхи | У тестах немає жодного файлового шляху; результати покриття — у каталозі, переданому параметром `--results-directory`. |
| Кінці рядків / кодування | `.gitattributes`: `* text=auto`, LF для `*.cs`, `*.md`, `*.json`; усі файли в UTF-8. CSV-експорт перевіряється з BOM явно. |
| Генерація кодів OTP | `ISecretGenerator` підмінено `FixedSecrets` (код завжди `123456`). |
