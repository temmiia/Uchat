using System.Security.Cryptography;
using System.Text;

namespace UChat.Server.Services;

public static class RefreshTokenGenerator
{
    public static string Generate()
    {
        return Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));
    }

    public static string Hash(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        return Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(token)));
    }
}
