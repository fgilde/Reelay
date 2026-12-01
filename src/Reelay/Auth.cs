using System.Security.Cryptography;
using System.Text;

internal static class Auth
{
    public static bool PasswordMatches(string expected, string? presented) =>
        !string.IsNullOrEmpty(presented)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented));
}
