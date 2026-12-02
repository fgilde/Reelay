namespace Reelay.Telegram;

public sealed record Post(long ChatId, int MessageId, long SenderId, string SenderName, string Text, IReadOnlyList<string> EntityUrls, DateTimeOffset Date,
    string? Video = null /* file name of a video file attached in Telegram */);

public sealed record TgChat(long Id, string Name, string Type /* "Gruppe" | "Kanal" */, int? Members);

public interface ITelegramGateway
{
    bool IsConnected { get; }
    string? AccountName { get; }
    // feeds phone / code / 2FA password; returns what is needed next:
    // "phone_number" | "verification_code" | "password" | null (logged in)
    Task<string?> LoginAsync(string? value, CancellationToken ct);
    Task LogoutAsync();
    Task<IReadOnlyList<TgChat>> ListChatsAsync(CancellationToken ct);
    // up to `limit` most recent messages with id > afterMessageId, oldest first
    Task<IReadOnlyList<Post>> HistoryAsync(long chatId, int afterMessageId, int limit, CancellationToken ct);
    event Func<Post, Task>? PostReceived;
}
