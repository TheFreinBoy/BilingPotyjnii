using Microsoft.EntityFrameworkCore;
using Billing.Core.Administration;
using Billing.Core.Common;

namespace Billing.Core.Accounts;

/// <summary>Профіль абонента (FR 2.1.3): номер телефону лише для читання.</summary>
public sealed class ProfileService(IBillingDb db, IAuditLog audit, AuthService auth)
{
    public static readonly string[] SupportedLanguages = ["uk", "en"];

    public async Task<User> GetAsync(int userId, CancellationToken ct = default) =>
        await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Користувача не знайдено.");

    /// <summary>
    /// Зберігає ім'я та мову одразу. Нова адреса e-mail не застосовується відразу: на неї надсилається
    /// код (<see cref="RequestEmailChangeAsync"/>), і вона зміниться лише після <see cref="ConfirmEmailChangeAsync"/>.
    /// Порожній e-mail (видалення адреси) застосовується одразу.
    /// </summary>
    public async Task<ProfileUpdate> UpdateAsync(int userId, string name, string? email, string language, CancellationToken ct = default)
    {
        var user = await GetAsync(userId, ct);
        name = (name ?? "").Trim();
        if (name.Length is < 2 or > 100)
            throw new ValidationException("INVALID_NAME", "Вкажіть ім'я (2–100 символів).");
        var normalizedEmail = EmailAddress.Normalize(email);
        if (normalizedEmail is not null && await db.Users.AnyAsync(u => u.Email == normalizedEmail && u.Id != userId, ct))
            throw new BillingException(ErrorCodes.EmailTaken, "Цей e-mail уже використовується іншим обліковим записом.");
        if (!SupportedLanguages.Contains(language))
            throw new ValidationException("INVALID_LANGUAGE", "Непідтримувана мова.");

        var changes = new List<string>();
        if (user.Name != name) changes.Add("name");
        if (normalizedEmail is null && user.Email is not null) changes.Add("email removed");
        if (user.Language != language) changes.Add($"language={language}");
        user.Name = name;
        if (normalizedEmail is null) user.Email = null;
        user.Language = language;
        if (changes.Count > 0)
            audit.Record(Actor.Of(user), AuditActions.ProfileUpdated, nameof(User), user.Id, string.Join(", ", changes));
        await db.SaveChangesAsync(ct);

        string? pending = null;
        if (normalizedEmail is not null && normalizedEmail != user.Email)
        {
            await auth.SendEmailCodeAsync(normalizedEmail, OtpPurpose.EmailChange, AuthService.CodeTtl, "Підтвердження нової адреси e-mail", ct);
            pending = normalizedEmail;
        }
        return new ProfileUpdate(user, pending);
    }

    /// <summary>Надсилає код підтвердження на нову адресу (повторне надсилання з кроку підтвердження).</summary>
    public async Task<string> RequestEmailChangeAsync(int userId, string? newEmail, CancellationToken ct = default)
    {
        var email = await CheckNewEmailAsync(userId, newEmail, ct);
        await auth.SendEmailCodeAsync(email, OtpPurpose.EmailChange, AuthService.CodeTtl, "Підтвердження нової адреси e-mail", ct);
        return email;
    }

    /// <summary>Застосовує нову адресу лише після правильного коду з листа, надісланого на неї.</summary>
    public async Task<User> ConfirmEmailChangeAsync(int userId, string? newEmail, string? code, CancellationToken ct = default)
    {
        var email = await CheckNewEmailAsync(userId, newEmail, ct);
        if (!await auth.ConsumeCodeAsync(email, OtpPurpose.EmailChange, code, ct))
            throw new BillingException(ErrorCodes.InvalidCode, "Невірний або прострочений код підтвердження.");
        var user = await GetAsync(userId, ct);
        user.Email = email;
        audit.Record(Actor.Of(user), AuditActions.EmailChanged, nameof(User), user.Id, "підтверджено кодом");
        await db.SaveChangesAsync(ct);
        return user;
    }

    private async Task<string> CheckNewEmailAsync(int userId, string? newEmail, CancellationToken ct)
    {
        var email = EmailAddress.Normalize(newEmail)
                    ?? throw new ValidationException(ErrorCodes.InvalidEmail, "Вкажіть адресу e-mail.");
        if (await db.Users.AnyAsync(u => u.Email == email && u.Id != userId, ct))
            throw new BillingException(ErrorCodes.EmailTaken, "Цей e-mail уже використовується іншим обліковим записом.");
        return email;
    }

    public async Task ChangePasswordAsync(int userId, string current, string next, CancellationToken ct = default)
    {
        var user = await GetAsync(userId, ct);
        if (!PasswordHasher.Verify(current ?? "", user.PasswordHash))
            throw new BillingException(ErrorCodes.InvalidCredentials, "Поточний пароль невірний.");
        PasswordPolicy.Validate(next);
        user.PasswordHash = PasswordHasher.Hash(next);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record(Actor.Of(user), AuditActions.PasswordReset, nameof(User), user.Id, "зміна в профілі");
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Результат збереження профілю: PendingEmail — адреса, що чекає на підтвердження кодом.</summary>
public sealed record ProfileUpdate(User User, string? PendingEmail);
