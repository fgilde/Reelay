using System.Security.Cryptography;
using System.Text;

namespace Reelay.Core;

// .strm target for a video file in Telegram. The key lets Jellyfin (no login cookie) fetch exactly this message.
public static class TelegramStream
{
    // random secret in the data volume, created once, so the keys survive a password change
    public static string LoadSecret(string dataDir)
    {
        var path = Path.Combine(dataDir, "stream.secret");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(path, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
        }
        return File.ReadAllText(path).Trim();
    }

    public static string Url(ReelayOptions o, long chatId, int messageId) =>
        $"{o.PublicUrl}/stream/{chatId}/{messageId}?k={Key(o.StreamSecret ?? o.Password, chatId, messageId)}";

    public static string Key(string secret, long chatId, int messageId) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{chatId}/{messageId}")))[..32];

    // links written before the secret existed were keyed with the password; they work as long as it is unchanged
    public static bool Valid(ReelayOptions o, long chatId, int messageId, string? key) =>
        key is not null && (Matches(o.StreamSecret, chatId, messageId, key) | Matches(o.Password, chatId, messageId, key));

    static bool Matches(string? secret, long chatId, int messageId, string key) =>
        secret is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Key(secret, chatId, messageId)), Encoding.ASCII.GetBytes(key));
}
