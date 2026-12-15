using Microsoft.EntityFrameworkCore;
using Billing.Core.Administration;
using Billing.Core.Common;

namespace Billing.Core.Accounts;

/// <summary>Профіль абонента (FR 2.1.3): номер телефону лише для читання.</summary>
public sealed class ProfileService(IBillingDb db, IAuditLog audit)
{
    public static readonly string[] SupportedLanguages = ["uk", "en"];

    public async Task<User> GetAsync(int userId, CancellationToken ct = default) =>
        await db.Users.FindAsync([userId], ct) ?? throw new NotFoundException(ErrorCodes.UserNotFound, "Користувача не знайдено.");

    public async Task<User> UpdateAsync(int userId, string name, string? email, string language, CancellationToken ct = default)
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
        if (user.Email != normalizedEmail) changes.Add("email");
        if (user.Language != language) changes.Add($"language={language}");
        user.Name = name;
        user.Email = normalizedEmail;
        user.Language = language;
        if (changes.Count > 0)
            audit.Record(Actor.Of(user), AuditActions.ProfileUpdated, nameof(User), user.Id, string.Join(", ", changes));
        await db.SaveChangesAsync(ct);
        return user;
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
