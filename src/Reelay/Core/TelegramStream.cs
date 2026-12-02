using System.Security.Cryptography;
using System.Text;

namespace Reelay.Core;

// .strm target for a video file in Telegram. The key lets Jellyfin (no login cookie) fetch exactly this message.
// ponytail: key is derived from REELAY_PASSWORD, so changing the password breaks existing .strm files
public static class TelegramStream
{
    public static string Url(ReelayOptions o, long chatId, int messageId) =>
        $"{o.PublicUrl}/stream/{chatId}/{messageId}?k={Key(o.Password, chatId, messageId)}";

    public static string Key(string password, long chatId, int messageId) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes($"{chatId}/{messageId}")))[..32];

    public static bool Valid(string password, long chatId, int messageId, string? key) =>
        key is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Key(password, chatId, messageId)), Encoding.ASCII.GetBytes(key));
}
