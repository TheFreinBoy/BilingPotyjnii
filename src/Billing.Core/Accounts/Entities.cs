namespace Billing.Core.Accounts;

public enum UserRole { Subscriber = 0, Support = 1, Admin = 2 }

public enum SubscriberCategory { Standard = 0, Youth = 1, Senior = 2 }

public class User
{
    public int Id { get; set; }
    /// <summary>Номер у форматі E.164 (+380XXXXXXXXX) — основний ідентифікатор, не редагується.</summary>
    public string Phone { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public string Language { get; set; } = "uk";
    public UserRole Role { get; set; }
    public SubscriberCategory Category { get; set; }
    public DateOnly? BirthDate { get; set; }
    /// <summary>Основний грошовий баланс, грн.</summary>
    public decimal Balance { get; set; }
    public bool IsBlocked { get; set; }
    /// <summary>Змінюється при виході/зміні пароля — інвалідує всі видані сесії (NFR-S-1).</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
}

public enum OtpPurpose { Register = 0, Login = 1, ResetPassword = 2, StaffMfa = 3, RegisterEmail = 4, LoginEmail = 5, ResetPasswordEmail = 6, EmailChange = 7 }

/// <summary>Одноразовий SMS-код. Зберігається лише хеш коду.</summary>
public class OtpCode
{
    public int Id { get; set; }
    /// <summary>Адресат коду: номер телефону (SMS) або e-mail (для RegisterEmail/LoginEmail).</summary>
    public string Phone { get; set; } = "";
    public OtpPurpose Purpose { get; set; }
    public string CodeHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public int FailedAttempts { get; set; }
}
