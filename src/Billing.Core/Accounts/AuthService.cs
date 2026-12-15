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

        var ttl = purpose == OtpPurpose.ResetPassword ? ResetCodeTtl : CodeTtl;
        var code = await IssueCodeAsync(phone, purpose, ttl, ct);
        await notifications.SendSmsAsync(phone, $"Код {Purpose(purpose)}: {code}. Дійсний {(int)ttl.TotalMinutes} хв. Нікому не повідомляйте.", ct);
    }

    /// <summary>Чи схожий введений логін на e-mail (інакше — номер телефону).</summary>
    public static bool IsEmail(string? login) => login?.Contains('@') == true;

    /// <summary>
    /// Реєстрація через e-mail, крок 1: перевіряє, що ні e-mail, ні номер (обов'язковий) ще не зайняті,
    /// і надсилає два коди: на пошту (підтвердження e-mail) і в SMS (підтвердження, що номер належить абоненту).
    /// </summary>
    public async Task<(string Email, string Phone)> RequestEmailRegistrationCodeAsync(string emailInput, string phoneInput, CancellationToken ct = default)
    {
        var email = EmailAddress.Normalize(emailInput)
                    ?? throw new ValidationException(ErrorCodes.InvalidEmail, "Вкажіть адресу e-mail.");
        var phone = PhoneNumber.Normalize(phoneInput);
        await EnsureFreeAsync(email, phone, ct);
        await SendEmailCodeAsync(email, OtpPurpose.RegisterEmail, CodeTtl, "Підтвердження реєстрації", ct);
        var smsCode = await IssueCodeAsync(phone, OtpPurpose.Register, CodeTtl, ct);
        await notifications.SendSmsAsync(phone, $"Код підтвердження номера: {smsCode}. Дійсний {(int)CodeTtl.TotalMinutes} хв. Нікому не повідомляйте.", ct);
        return (email, phone);
    }

    /// <summary>
    /// Реєстрація через e-mail, крок 2: код з листа + код з SMS + пароль.
    /// Коди погашаються лише тоді, коли обидва правильні: помилка в одному не «спалює» інший.
    /// </summary>
    public async Task<User> RegisterWithEmailAsync(string emailInput, string phoneInput, string emailCode, string smsCode,
        string password, string name, DateOnly? birthDate = null, string language = "uk", CancellationToken ct = default)
    {
        var email = EmailAddress.Normalize(emailInput)
                    ?? throw new ValidationException(ErrorCodes.InvalidEmail, "Вкажіть адресу e-mail.");
        var phone = PhoneNumber.Normalize(phoneInput);
        PasswordPolicy.Validate(password);
        name = ValidateName(name);
        await EnsureFreeAsync(email, phone, ct);
        var emailOtp = await CheckCodeAsync(email, OtpPurpose.RegisterEmail, emailCode, ct);
        var smsOtp = await CheckCodeAsync(phone, OtpPurpose.Register, smsCode, ct);
        if (emailOtp is null || smsOtp is null)
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код підтвердження.");
        emailOtp.UsedAt = smsOtp.UsedAt = clock.Now();
        return await CreateSubscriberAsync(phone, email, name, password, birthDate, language, "email", ct);
    }

    /// <summary>Видає код на e-mail і надсилає лист (реєстрація, вхід, відновлення, зміна адреси).</summary>
    public async Task SendEmailCodeAsync(string email, OtpPurpose purpose, TimeSpan ttl, string subject, CancellationToken ct = default)
    {
        var code = await IssueCodeAsync(email, purpose, ttl, ct);
        await notifications.SendEmailAsync(email, subject,
            $"Код {Purpose(purpose)}: {code}. Дійсний {(int)ttl.TotalMinutes} хв. Нікому не повідомляйте.", ct);
    }

    /// <summary>
    /// Відновлення пароля, крок 1: код у SMS (якщо введено номер) або листом (якщо e-mail). Діє 15 хвилин.
    /// Повертає нормалізований логін.
    /// </summary>
    public async Task<string> RequestPasswordResetAsync(string login, CancellationToken ct = default)
    {
        if (!IsEmail(login))
        {
            var phone = PhoneNumber.Normalize(login);
            await RequestCodeAsync(phone, OtpPurpose.ResetPassword, ct);
            return phone;
        }
        var email = EmailAddress.Normalize(login)!;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct)
                   ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента з таким e-mail не знайдено.");
        EnsureNotBlocked(user);
        await SendEmailCodeAsync(email, OtpPurpose.ResetPasswordEmail, ResetCodeTtl, "Відновлення пароля", ct);
        return email;
    }

    /// <summary>Надсилає код входу на телефон (SMS) або на e-mail — залежно від введеного логіна.</summary>
    public async Task<string> RequestLoginCodeAsync(string login, CancellationToken ct = default)
    {
        if (!IsEmail(login))
        {
            var phone = PhoneNumber.Normalize(login);
            await RequestCodeAsync(phone, OtpPurpose.Login, ct);
            return phone;
        }
        var email = EmailAddress.Normalize(login)!;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct)
                   ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Абонента з таким e-mail не знайдено.");
        EnsureNotBlocked(user);
        var code = await IssueCodeAsync(email, OtpPurpose.LoginEmail, CodeTtl, ct);
        await notifications.SendEmailAsync(email, "Код входу", $"Код входу: {code}. Дійсний {(int)CodeTtl.TotalMinutes} хв. Нікому не повідомляйте.", ct);
        return email;
    }

    private async Task<string> IssueCodeAsync(string target, OtpPurpose purpose, TimeSpan ttl, CancellationToken ct)
    {
        var now = clock.Now();
        foreach (var old in await db.OtpCodes.Where(c => c.Phone == target && c.Purpose == purpose && c.UsedAt == null).ToListAsync(ct))
            old.UsedAt = now;
        var code = secrets.NumericCode(CodeLength);
        db.OtpCodes.Add(new OtpCode
        {
            Phone = target, Purpose = purpose, CodeHash = PasswordHasher.HashCode(target, code),
            CreatedAt = now, ExpiresAt = now.Add(ttl),
        });
        await db.SaveChangesAsync(ct);
        return code;
    }

    private static string Purpose(OtpPurpose purpose) => purpose switch
    {
        OtpPurpose.Register or OtpPurpose.RegisterEmail => "реєстрації",
        OtpPurpose.Login or OtpPurpose.LoginEmail => "входу",
        OtpPurpose.ResetPassword or OtpPurpose.ResetPasswordEmail => "відновлення пароля",
        OtpPurpose.EmailChange => "підтвердження нової адреси",
        _ => "підтвердження входу",
    };

    private async Task EnsureFreeAsync(string? email, string phone, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.Phone == phone, ct))
            throw new BillingException(ErrorCodes.PhoneTaken, "Номер уже зареєстровано. Увійдіть або відновіть пароль.");
        if (email is not null && await db.Users.AnyAsync(u => u.Email == email, ct))
            throw new BillingException(ErrorCodes.EmailTaken, "Цей e-mail уже зареєстровано. Увійдіть або відновіть пароль.");
    }

    private static string ValidateName(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 2 or > 100)
            throw new ValidationException("INVALID_NAME", "Вкажіть ім'я (2–100 символів).");
        return name;
    }

    private async Task<User> CreateSubscriberAsync(string phone, string? email, string name, string password,
        DateOnly? birthDate, string language, string method, CancellationToken ct)
    {
        var user = new User
        {
            Phone = phone, Email = email, Name = name, PasswordHash = PasswordHasher.Hash(password),
            Role = UserRole.Subscriber, BirthDate = birthDate, Language = language is "en" ? "en" : "uk",
            Category = await settings.CategoryForAsync(birthDate, ct), CreatedAt = clock.Now(), LastLoginAt = clock.Now(),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        audit.Record(Actor.Of(user), AuditActions.Register, nameof(User), user.Id, email is null ? phone : $"{phone}, {email} ({method})");
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>
    /// Перевіряє та «погашає» код. Неправильний, прострочений або вже використаний код не приймається;
    /// після <see cref="MaxAttempts"/> невдалих спроб код анулюється.
    /// </summary>
    public async Task<bool> ConsumeCodeAsync(string phone, OtpPurpose purpose, string? code, CancellationToken ct = default)
    {
        var otp = await CheckCodeAsync(phone, purpose, code, ct);
        if (otp is null) return false;
        otp.UsedAt = clock.Now();
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Перевіряє код, не погашаючи його (невдала спроба зараховується й зберігається).
    /// Повертає запис коду, якщо він правильний; викликач сам позначає UsedAt.
    /// </summary>
    private async Task<OtpCode?> CheckCodeAsync(string target, OtpPurpose purpose, string? code, CancellationToken ct)
    {
        var now = clock.Now();
        var otp = await db.OtpCodes
            .Where(c => c.Phone == target && c.Purpose == purpose && c.UsedAt == null)
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync(ct);
        if (otp is null || otp.ExpiresAt <= now || otp.FailedAttempts >= MaxAttempts)
            return null;
        if (string.IsNullOrWhiteSpace(code) || PasswordHasher.HashCode(target, code.Trim()) != otp.CodeHash)
        {
            otp.FailedAttempts++;
            if (otp.FailedAttempts >= MaxAttempts) otp.UsedAt = now;
            await db.SaveChangesAsync(ct);
            return null;
        }
        return otp;
    }

    public async Task<User> RegisterAsync(string phoneInput, string code, string password, string name,
        DateOnly? birthDate = null, string language = "uk", CancellationToken ct = default)
    {
        var phone = PhoneNumber.Normalize(phoneInput);
        PasswordPolicy.Validate(password);
        name = ValidateName(name);
        await EnsureFreeAsync(null, phone, ct);
        if (!await ConsumeCodeAsync(phone, OtpPurpose.Register, code, ct))
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код підтвердження.");
        return await CreateSubscriberAsync(phone, null, name, password, birthDate, language, "phone", ct);
    }

    /// <summary>Вхід за паролем. Для працівників оператора після цього потрібен SMS-код (MFA).</summary>
    /// <param name="login">Номер телефону або e-mail.</param>
    public async Task<User> LoginWithPasswordAsync(string login, string password, CancellationToken ct = default)
    {
        User? user;
        string phone;
        if (IsEmail(login))
        {
            phone = (login ?? "").Trim().ToLowerInvariant();
            user = await db.Users.FirstOrDefaultAsync(u => u.Email == phone, ct);
        }
        else
        {
            if (!PhoneNumber.TryNormalize(login, out phone))
                throw new BillingException(ErrorCodes.InvalidCredentials, "Невірний номер або пароль.");
            user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone, ct);
        }
        if (user is null || string.IsNullOrEmpty(password) || !PasswordHasher.Verify(password, user.PasswordHash))
        {
            audit.Record(Actor.System(phone), AuditActions.LoginFailed, nameof(User), user?.Id, "Невірний пароль");
            await db.SaveChangesAsync(ct);
            throw new BillingException(ErrorCodes.InvalidCredentials, "Невірний номер або пароль.");
        }
        EnsureNotBlocked(user);
        if (PasswordHasher.NeedsRehash(user.PasswordHash))
        {
            // Прозорий перехід зі старого PBKDF2 (або слабшої вартості) на bcrypt — пароль відомий лише тут.
            user.PasswordHash = PasswordHasher.Hash(password);
            await db.SaveChangesAsync(ct);
        }
        if (user.Role == UserRole.Subscriber)
            await MarkLoginAsync(user, "password", ct);
        return user;
    }

    /// <summary>Вхід абонента за одноразовим кодом (US1): сеанс відкривається саме для того номера, для якого запитано код.</summary>
    public async Task<User> LoginWithCodeAsync(string login, string code, CancellationToken ct = default)
    {
        var byEmail = IsEmail(login);
        var target = byEmail ? EmailAddress.Normalize(login)! : PhoneNumber.Normalize(login);
        var user = await db.Users.FirstOrDefaultAsync(u => byEmail ? u.Email == target : u.Phone == target, ct)
                   ?? throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        if (!await ConsumeCodeAsync(target, byEmail ? OtpPurpose.LoginEmail : OtpPurpose.Login, code, ct))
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

    /// <summary>Відновлення пароля, крок 2: логін (телефон або e-mail) + код + новий пароль.</summary>
    public async Task ResetPasswordAsync(string login, string code, string newPassword, CancellationToken ct = default)
    {
        string target;
        OtpPurpose purpose;
        User? user;
        if (IsEmail(login))
        {
            target = EmailAddress.Normalize(login)!;
            purpose = OtpPurpose.ResetPasswordEmail;
            PasswordPolicy.Validate(newPassword);
            user = await db.Users.FirstOrDefaultAsync(u => u.Email == target, ct);
        }
        else
        {
            target = PhoneNumber.Normalize(login);
            purpose = OtpPurpose.ResetPassword;
            PasswordPolicy.Validate(newPassword);
            user = await db.Users.FirstOrDefaultAsync(u => u.Phone == target, ct);
        }
        if (user is null)
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код.");
        if (!await ConsumeCodeAsync(target, purpose, code, ct))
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
