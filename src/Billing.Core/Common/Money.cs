using System.Globalization;

namespace Billing.Core.Common;

/// <summary>Правила роботи з гривневими сумами (NFR-C-4: точність до копійок, лише decimal).</summary>
public static class Money
{
    public const decimal MinAmount = 0.01m;
    public const decimal MaxTopUp = 100_000m;

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Перевіряє суму поповнення/оплати: 0.01 … 100 000, не більше двох знаків після коми.</summary>
    public static decimal ValidateAmount(decimal amount, decimal max = MaxTopUp)
    {
        if (amount < MinAmount)
            throw new ValidationException(ErrorCodes.InvalidAmount, "Сума має бути більшою за нуль.");
        if (amount > max)
            throw new ValidationException(ErrorCodes.InvalidAmount, $"Сума не може перевищувати {Format(max)}.");
        if (decimal.Round(amount, 2) != amount)
            throw new ValidationException(ErrorCodes.InvalidAmount, "Сума може містити не більше двох знаків після коми.");
        return amount;
    }

    /// <summary>Розбирає рядок суми з крапкою або комою незалежно від регіональних налаштувань ОС.</summary>
    public static decimal Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ValidationException(ErrorCodes.InvalidAmount, "Введіть суму.");
        var normalized = text.Trim().Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var value))
            throw new ValidationException(ErrorCodes.InvalidAmount, "Сума має бути числом.");
        return ValidateAmount(value);
    }

    public static string Format(decimal value) =>
        value.ToString("#,0.00", CultureInfo.InvariantCulture).Replace(",", " ") + " грн";
}
