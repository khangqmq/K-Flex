using System.Buffers;
using System.Security.Cryptography;

namespace Netflix.Modules.Identity;

public static class AccountToken
{
    public static string Create() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static byte[]? Hash(string? token)
    {
        Span<byte> bytes = stackalloc byte[32];
        return token is { Length: 64 } && Convert.FromHexString(token, bytes, out _, out _) == OperationStatus.Done
            ? SHA256.HashData(bytes)
            : null;
    }
}
