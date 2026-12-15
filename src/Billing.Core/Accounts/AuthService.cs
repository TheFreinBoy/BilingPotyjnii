using Billing.Core.Administration;
using Billing.Core.Common;
using Billing.Core.Notifications;
using Billing.Core.Tariffs;
using Microsoft.EntityFrameworkCore;

namespace Billing.Core.Accounts;

/// <summary>
/// Реєстрація, вхід і відновлення доступу за номером телефону з одноразовим SMS-кодом
/// (FR 2.1.1, 2.1.2; NFR-S-1, NFR-S-2). Для працівників оператора — другий фактор (NFR-S-5).
/// </summary>
public sealed class AuthService(
    IBillingDb db,
    NotificationService notifications,
    ISecretGenerator secrets,
    SettingsService settings,
    IAuditLog audit,
    TimeProvider clock)
{
    public const int CodeLength = 6;
    public const int MaxAttempts = 5;
    public static readonly TimeSpan CodeTtl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ResetCodeTtl = TimeSpan.FromMinutes(15);

    /// <summary>Надсилає SMS-код. Попередні невикористані коди того ж призначення анулюються.</summary>
    public async Task RequestCodeAsync(string phoneInput, OtpPurpose purpose, CancellationToken ct = default)
    {
        var phone = PhoneNumber.Normalize(phoneInput);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone, ct);
        if (purpose == OtpPurpose.Register && user is not null)
            throw new BillingException(ErrorCodes.PhoneTaken, "Номер уже зареєстровано. Увійдіть або відновіть пароль.");
        if (purpose != OtpPurpose.Register && user is null)
            throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента з таким номером не знайдено.");
        if (user?.IsBlocked == true)
            throw new BillingException(ErrorCodes.AccountBlocked, "Обліковий запис заблоковано. Зверніться до підтримки.");

        var now = clock.Now();
        foreach (var old in await db.OtpCodes.Where(c => c.Phone == phone && c.Purpose == purpose && c.UsedAt == null).ToListAsync(ct))
            old.UsedAt = now;

        var code = secrets.NumericCode(CodeLength);
        var ttl = purpose == OtpPurpose.ResetPassword ? ResetCodeTtl : CodeTtl;
        db.OtpCodes.Add(new OtpCode
        {
            Phone = phone, Purpose = purpose, CodeHash = PasswordHasher.HashCode(phone, code),
            CreatedAt = now, ExpiresAt = now.Add(ttl),
        });
        await db.SaveChangesAsync(ct);
        var what = purpose switch
        {
            OtpPurpose.Register => "реєстрації",
            OtpPurpose.Login => "входу",
            OtpPurpose.ResetPassword => "відновлення пароля",
            _ => "підтвердження входу",
        };
        await notifications.SendSmsAsync(phone, $"Код {what}: {code}. Дійсний {(int)ttl.TotalMinutes} хв. Нікому не повідомляйте.", ct);
    }

    /// <summary>
    /// Перевіряє та «погашає» код. Неправильний, прострочений або вже використаний код не приймається;
    /// після <see cref="MaxAttempts"/> невдалих спроб код анулюється.
    /// </summary>
    public async Task<bool> ConsumeCodeAsync(string phone, OtpPurpose purpose, string? code, CancellationToken ct = default)
    {
        var now = clock.Now();
        var otp = await db.OtpCodes
            .Where(c => c.Phone == phone && c.Purpose == purpose && c.UsedAt == null)
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync(ct);
        if (otp is null || otp.ExpiresAt <= now || otp.FailedAttempts >= MaxAttempts)
            return false;
        if (string.IsNullOrWhiteSpace(code) || PasswordHasher.HashCode(phone, code.Trim()) != otp.CodeHash)
        {
            otp.FailedAttempts++;
            if (otp.FailedAttempts >= MaxAttempts) otp.UsedAt = now;
            await db.SaveChangesAsync(ct);
            return false;
        }
        otp.UsedAt = now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<User> RegisterAsync(string phoneInput, string code, string password, string name,
        DateOnly? birthDate = null, string language = "uk", CancellationToken ct = default)
    {
        var phone = PhoneNumber.Normalize(phoneInput);
        PasswordPolicy.Validate(password);
        name = (name ?? "").Trim();
        if (name.Length is < 2 or > 100)
            throw new ValidationException("INVALID_NAME", "Вкажіть ім'я (2–100 символів).");
        if (await db.Users.AnyAsync(u => u.Phone == phone, ct))
            throw new BillingException(ErrorCodes.PhoneTaken, "Номер уже зареєстровано.");
        if (!await ConsumeCodeAsync(phone, OtpPurpose.Register, code, ct))
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код підтвердження.");

        var user = new User
        {
            Phone = phone, Name = name, PasswordHash = PasswordHasher.Hash(password),
            Role = UserRole.Subscriber, BirthDate = birthDate, Language = language is "en" ? "en" : "uk",
            Category = await settings.CategoryForAsync(birthDate, ct), CreatedAt = clock.Now(), LastLoginAt = clock.Now(),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        audit.Record(Actor.Of(user), AuditActions.Register, nameof(User), user.Id, phone);
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>Вхід за паролем. Для працівників оператора після цього потрібен SMS-код (MFA).</summary>
    public async Task<User> LoginWithPasswordAsync(string phoneInput, string password, CancellationToken ct = default)
    {
        if (!PhoneNumber.TryNormalize(phoneInput, out var phone))
            throw new BillingException(ErrorCodes.InvalidCredentials, "Невірний номер або пароль.");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone, ct);
        if (user is null || string.IsNullOrEmpty(password) || !PasswordHasher.Verify(password, user.PasswordHash))
        {
            audit.Record(Actor.System(phone), AuditActions.LoginFailed, nameof(User), user?.Id, "Невірний пароль");
            await db.SaveChangesAsync(ct);
            throw new BillingException(ErrorCodes.InvalidCredentials, "Невірний номер або пароль.");
        }
        EnsureNotBlocked(user);
        if (user.Role == UserRole.Subscriber)
            await MarkLoginAsync(user, "password", ct);
        return user;
    }

    /// <summary>Вхід абонента за одноразовим кодом (US1): сеанс відкривається саме для того номера, для якого запитано код.</summary>
    public async Task<User> LoginWithCodeAsync(string phoneInput, string code, CancellationToken ct = default)
    {
        var phone = PhoneNumber.Normalize(phoneInput);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone, ct)
                   ?? throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        if (!await ConsumeCodeAsync(phone, OtpPurpose.Login, code, ct))
        {
            audit.Record(Actor.Of(user), AuditActions.LoginFailed, nameof(User), user.Id, "Невірний код");
            await db.SaveChangesAsync(ct);
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        }
        EnsureNotBlocked(user);
        await MarkLoginAsync(user, "otp", ct);
        return user;
    }

    /// <summary>Другий фактор для адміністратора/підтримки (NFR-S-5).</summary>
    public async Task<User> CompleteStaffMfaAsync(int userId, string code, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Користувача не знайдено.");
        if (!await ConsumeCodeAsync(user.Phone, OtpPurpose.StaffMfa, code, ct))
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        EnsureNotBlocked(user);
        await MarkLoginAsync(user, "password+sms", ct);
        return user;
    }

    public async Task ResetPasswordAsync(string phoneInput, string code, string newPassword, CancellationToken ct = default)
    {
        var phone = PhoneNumber.Normalize(phoneInput);
        PasswordPolicy.Validate(newPassword);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone, ct)
                   ?? throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        if (!await ConsumeCodeAsync(phone, OtpPurpose.ResetPassword, code, ct))
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record(Actor.Of(user), AuditActions.PasswordReset, nameof(User), user.Id);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Завершення сесії на сервері: змінений штамп інвалідує всі cookie (NFR-S-1).</summary>
    public async Task LogoutAsync(int userId, CancellationToken ct = default)
    {
        var user = await db.Users.FindAsync([userId], ct);
        if (user is null) return;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record(Actor.Of(user), AuditActions.Logout, nameof(User), user.Id);
        await db.SaveChangesAsync(ct);
    }

    private static void EnsureNotBlocked(User user)
    {
        if (user.IsBlocked)
            throw new BillingException(ErrorCodes.AccountBlocked, "Обліковий запис заблоковано. Зверніться до підтримки.");
    }

    private async Task MarkLoginAsync(User user, string method, CancellationToken ct)
    {
        user.LastLoginAt = clock.Now();
        audit.Record(Actor.Of(user), AuditActions.Login, nameof(User), user.Id, method);
        await db.SaveChangesAsync(ct);
    }
}
