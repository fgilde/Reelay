namespace Reelay.Telegram;

public sealed record Post(long ChatId, int MessageId, long SenderId, string SenderName, string Text, IReadOnlyList<string> EntityUrls, DateTimeOffset Date);
