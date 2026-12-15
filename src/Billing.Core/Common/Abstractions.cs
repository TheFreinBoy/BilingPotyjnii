using Billing.Core.Accounts;

namespace Billing.Core.Common;

/// <summary>Хто виконує дію: абонент, працівник оператора або зовнішня система.</summary>
public sealed record Actor(int? UserId, string Name, UserRole? Role)
{
    public static Actor System(string name = "system") => new(null, name, null);
    public static Actor Of(User user) => new(user.Id, $"{user.Name} ({user.Phone})", user.Role);
    public bool IsAdmin => Role == UserRole.Admin;
    public bool IsSupport => Role == UserRole.Support;
}

/// <summary>Генератор одноразових кодів і випадкових ключів (підміняється в тестах).</summary>
public interface ISecretGenerator
{
    string NumericCode(int digits);
    string Token(int bytes = 24);
}
