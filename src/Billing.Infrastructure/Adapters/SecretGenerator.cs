using System.Security.Cryptography;
using Billing.Core.Common;

namespace Billing.Infrastructure.Adapters;

public sealed class SecretGenerator : ISecretGenerator
{
    public string NumericCode(int digits) =>
        string.Concat(Enumerable.Range(0, digits).Select(_ => RandomNumberGenerator.GetInt32(0, 10)));

    public string Token(int bytes = 24) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();
}
