using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Billing.Core.Common;

namespace Billing.Core.Accounts;

/// <summary>Нормалізація та перевірка українських мобільних номерів.</summary>
public static partial class PhoneNumber
{
    [GeneratedRegex(@"^\+380\d{9}$")]
    private static partial Regex E164();

    /// <summary>Приймає +380XXXXXXXXX, 380XXXXXXXXX або 0XXXXXXXXX (пробіли, дужки та дефіси ігноруються).</summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new ValidationException(ErrorCodes.InvalidPhone, "Введіть номер телефону.");
        var digits = new string(input.Where(c => char.IsDigit(c) || c == '+').ToArray());
        if (digits.StartsWith("0") && digits.Length == 10) digits = "+38" + digits;
        else if (digits.StartsWith("380") && digits.Length == 12) digits = "+" + digits;
        if (!E164().IsMatch(digits))
            throw new ValidationException(ErrorCodes.InvalidPhone, "Номер має бути у форматі +380XXXXXXXXX.");
        if (digits.StartsWith(DeletedPrefix, StringComparison.Ordinal))
            throw new ValidationException(ErrorCodes.InvalidPhone, "Такого коду оператора не існує.");
        return digits;
    }

    /// <summary>
    /// Зарезервований діапазон для видалених (анонімізованих) акаунтів: +38000 + 7-значний id.
    /// Коду оператора «00» в Україні не існує, тому такі номери не збігаються з реальними,
    /// а Normalize їх не приймає — їх неможливо зареєструвати чи використати для входу.
    /// </summary>
    public const string DeletedPrefix = "+38000";

    public static string DeletedPlaceholder(int userId) =>
        userId is > 0 and <= 9_999_999
            ? DeletedPrefix + userId.ToString("D7", System.Globalization.CultureInfo.InvariantCulture)
            : throw new ArgumentOutOfRangeException(nameof(userId));

    public static bool TryNormalize(string? input, out string phone)
    {
        try { phone = Normalize(input); return true; }
        catch (ValidationException) { phone = ""; return false; }
    }

    /// <summary>Маскує номер для відображення: +380 67 *** ** 33.</summary>
    public static string Mask(string phone) =>
        phone.Length == 13 ? $"{phone[..4]} {phone[4..6]} *** ** {phone[^2..]}" : phone;
}

/// <summary>Політика складності пароля (NFR-S-1).</summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;

    public static void Validate(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            throw new ValidationException(ErrorCodes.WeakPassword, $"Пароль має містити щонайменше {MinLength} символів.");
        if (!password.Any(char.IsDigit) || !password.Any(char.IsLetter))
            throw new ValidationException(ErrorCodes.WeakPassword, "Пароль має містити літери та цифри.");
        if (password.Length > 128)
            throw new ValidationException(ErrorCodes.WeakPassword, "Пароль занадто довгий.");
    }
}

/// <summary>
/// Хешування паролів bcrypt (NFR-S-1). Старі хеші PBKDF2-SHA256 («pbkdf2$...») ще перевіряються
/// й автоматично переводяться на bcrypt під час успішного входу (<see cref="NeedsRehash"/>).
/// </summary>
public static class PasswordHasher
{
    /// <summary>Вартість bcrypt (2^N раундів). У тестах зменшується для швидкості.</summary>
    public static int WorkFactor { get; set; } = 11;

    public static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);

    public static bool Verify(string password, string stored)
    {
        if (string.IsNullOrEmpty(stored) || password is null) return false;
        if (stored.StartsWith("pbkdf2$", StringComparison.Ordinal)) return VerifyLegacyPbkdf2(password, stored);
        try { return BCrypt.Net.BCrypt.Verify(password, stored); }
        catch (Exception e) when (e is BCrypt.Net.SaltParseException or ArgumentException) { return false; }
    }

    /// <summary>Хеш у застарілому форматі або зі слабшою вартістю — його слід перерахувати.</summary>
    public static bool NeedsRehash(string stored)
    {
        if (stored.StartsWith("pbkdf2$", StringComparison.Ordinal)) return true;
        try { return BCrypt.Net.BCrypt.PasswordNeedsRehash(stored, WorkFactor); }
        catch (Exception e) when (e is BCrypt.Net.SaltParseException or ArgumentException) { return true; }
    }

    /// <summary>Застарілий формат pbkdf2$ітерації$сіль$хеш — лише для сумісності й тестів.</summary>
    public static string HashLegacyPbkdf2(string password, int iterations = 100_000)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool VerifyLegacyPbkdf2(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }

    /// <summary>SHA-256 для одноразових кодів (короткоживучі, тому без повільного KDF).</summary>
    public static string HashCode(string phone, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{phone}:{code}")));
}

public static class EmailAddress
{
    public static string? Normalize(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        email = email.Trim();
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || !email.Contains('.'))
            throw new ValidationException(ErrorCodes.InvalidEmail, "Некоректна адреса e-mail.");
        return email.ToLowerInvariant();
    }
}

/// <summary>Визначення категорії абонента за віком (FR 1.2.1, 1.2.2).</summary>
public static class CategoryPolicy
{
    public static void ValidateThresholds(int youthMaxAge, int seniorMinAge)
    {
        if (youthMaxAge < 14 || seniorMinAge > 100 || youthMaxAge >= seniorMinAge)
            throw new ValidationException(ErrorCodes.InvalidSettings,
                "Вікові діапазони перекриваються: максимальний вік молодіжної категорії має бути меншим за мінімальний вік сеньйорської.");
    }

    public static int Age(DateOnly birthDate, DateOnly today)
    {
        var age = today.Year - birthDate.Year;
        if (birthDate > today.AddYears(-age)) age--;
        return age;
    }

    public static SubscriberCategory Determine(DateOnly? birthDate, DateOnly today, int youthMaxAge, int seniorMinAge)
    {
        if (birthDate is null) return SubscriberCategory.Standard;
        var age = Age(birthDate.Value, today);
        if (age <= youthMaxAge) return SubscriberCategory.Youth;
        if (age >= seniorMinAge) return SubscriberCategory.Senior;
        return SubscriberCategory.Standard;
    }
}
