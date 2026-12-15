# TDD-журнал: BILL-32 (US19) — статус місячного ліміту трафіку (завдання 2)

**Історія.** Як абонент, я хочу встановити місячний ліміт мобільного інтернету, щоб отримати попередження на 80 %
і щоб сесії блокувалися після 100 %.
**Функція.** `LimitPolicy.GetStatus(usedMb, limitMb)` → `Normal` (< 80 %), `Warning` (80–100 % включно), `Exceeded` (> 100 %).
Функції не було в коді — її написано з нуля двома повними циклами Red–Green–Refactor.

## Коміти

```
1d163d0 test: boundary tests for LimitPolicy.GetStatus (BILL-32)          ← Red 1
db66703 feat: implement LimitPolicy.GetStatus (BILL-32)                    ← Green 1
99283c1 test: reject non-positive limit and negative usage (BILL-32)       ← Red 2
d25a4b9 fix: validate limit > 0 and usage >= 0 (BILL-32)                   ← Green 2
408484d refactor: extract WarningThreshold constant, add helpers (BILL-32) ← Refactor
```

## Цикл 1

**Red** (`1d163d0`). Параметризований тест на граничні значення; заглушка кидає `NotImplementedException`.

```csharp
[Theory]
[InlineData("0", "1000", LimitStatus.Normal)]
[InlineData("799.99", "1000", LimitStatus.Normal)]
[InlineData("800", "1000", LimitStatus.Warning)]
[InlineData("1000", "1000", LimitStatus.Warning)]
[InlineData("1000.01", "1000", LimitStatus.Exceeded)]
public void GetStatus_ReturnsStatusByBoundaries(string used, string limit, LimitStatus expected)
{
    var status = LimitPolicy.GetStatus(D(used), D(limit));

    Assert.Equal(expected, status);
}
```

```
$ dotnet test
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_ReturnsStatusByBoundaries(used: "800", limit: "1000", expected: Warning) [119 ms]
       System.NotImplementedException : The method or operation is not implemented.
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_ReturnsStatusByBoundaries(used: "1000.01", limit: "1000", expected: Exceeded) [< 1 ms]
       System.NotImplementedException : The method or operation is not implemented.
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_ReturnsStatusByBoundaries(used: "1000", limit: "1000", expected: Warning) [< 1 ms]
       System.NotImplementedException : The method or operation is not implemented.
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_ReturnsStatusByBoundaries(used: "0", limit: "1000", expected: Normal) [< 1 ms]
       System.NotImplementedException : The method or operation is not implemented.
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_ReturnsStatusByBoundaries(used: "799.99", limit: "1000", expected: Normal) [< 1 ms]
       System.NotImplementedException : The method or operation is not implemented.
    Не пройден!: не пройдено     5, пройдено     0, пропущено     0, всего     5, длительность 167 ms. - Billing.Tests.dll (net10.0)
```

**Green** (`db66703`). Мінімальний код:

```csharp
public static LimitStatus GetStatus(decimal usedMb, decimal limitMb)
{
    if (usedMb > limitMb)
        return LimitStatus.Exceeded;
    if (usedMb >= limitMb * 0.8m)
        return LimitStatus.Warning;
    return LimitStatus.Normal;
}
```

```
$ dotnet test
    Пройден!   : не пройдено     0, пройдено     5, пропущено     0, всего     5, длительность 33 ms. - Billing.Tests.dll (net10.0)
```

## Цикл 2

**Red** (`99283c1`). Вимога: ліміт має бути додатним, використання — невід'ємним. Поточний код мовчки повертає
`Exceeded` для ліміту 0, тому нові тести падають з осмисленою причиною:

```csharp
[Theory]
[InlineData("0")]
[InlineData("-1")]
public void GetStatus_RejectsNonPositiveLimit(string limit)
{
    var ex = Assert.Throws<ValidationException>(() => LimitPolicy.GetStatus(0m, D(limit)));

    Assert.Equal(ErrorCodes.InvalidLimit, ex.Code);
}
```

```
$ dotnet test
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_RejectsNonPositiveLimit(limit: "-1") [3 ms]
       Assert.Throws() Failure: No exception was thrown
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_RejectsNonPositiveLimit(limit: "0") [< 1 ms]
       Assert.Throws() Failure: No exception was thrown
      Не пройден Billing.Tests.Unit.LimitPolicyTests.GetStatus_RejectsNegativeUsage [< 1 ms]
       Assert.Throws() Failure: No exception was thrown
    Не пройден!: не пройдено     3, пройдено     5, пропущено     0, всего     8, длительность 40 ms. - Billing.Tests.dll (net10.0)
```

**Green** (`d25a4b9`):

```csharp
if (limitMb <= 0)
    throw new ValidationException(ErrorCodes.InvalidLimit, "Ліміт має бути більшим за нуль.");
if (usedMb < 0)
    throw new ValidationException(ErrorCodes.InvalidLimit, "Спожитий обсяг не може бути від'ємним.");
```

```
$ dotnet test        # стан репозиторію на коміті d25a4b9
    Пройден!   : не пройдено     0, пройдено     8, пропущено     0, всего     8, длительность 113 ms. - Billing.Tests.dll (net10.0)
```

**Refactor** (`408484d`). Магічне число `0.8m` винесено в `WarningThreshold`, умова стиснута до тернарного
виразу, додано допоміжні `UsagePercent` (індикатор у кабінеті) та `WouldExceed` (блокування сесії) — поведінка
`GetStatus` не змінилась, тести лишились зеленими:

```
$ dotnet test        # стан репозиторію на коміті 408484d
    Пройден!   : не пройдено     0, пройдено     8, пропущено     0, всего     8, длительность 160 ms. - Billing.Tests.dll (net10.0)
```

## Далі: інтеграція в тарифікацію

`BillingService.RateUsageAsync` використовує `LimitPolicy` для попередження (80 %) і блокування (> 100 %);
надсилання SMS перевіряють mock-тести `NotificationMockTests` (TC-05…TC-08 у `docs/test-cases.md`).
Мутанти M01–M04 у `LimitPolicy` убиваються цими тестами (`docs/mutation-testing.md`).

## Незалежність тестів

Той самий тест окремо за назвою і в складі повного набору дає однаковий результат:

```
$ dotnet test --filter "FullyQualifiedName~NotificationMockTests.RateUsage_NextMonth_WarningSentAgain"
    Пройден!   : не пройдено     0, пройдено     1, пропущено     0, всего     1, длительность 2 s. - Billing.Tests.dll (net10.0)
$ dotnet test
    Пройден!   : не пройдено     0, пройдено   184, пропущено     0, всего   184, длительность 4 s. - Billing.Tests.dll (net10.0)
```
