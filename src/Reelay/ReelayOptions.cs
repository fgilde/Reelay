public sealed class ReelayConfigException(string message) : Exception(message);

public sealed record ReelayOptions(
    string Password, int TgApiId, string TgApiHash, string Library, string Data,
    string? JellyfinUrl, string? JellyfinKey, string? PublicUrl = null)
{
    // signs /stream links (TelegramStream); null = REELAY_PASSWORD
    public string? StreamSecret { get; init; }

    public static ReelayOptions FromEnvironment(IReadOnlyDictionary<string, string?> env)
    {
        string? Get(string k) => env.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        string Req(string k) => Get(k) ?? throw new ReelayConfigException($"{k} is required");

        if (!int.TryParse(Req("REELAY_TG_API_ID"), out var apiId))
            throw new ReelayConfigException("REELAY_TG_API_ID must be a number");

        return new(Req("REELAY_PASSWORD"), apiId, Req("REELAY_TG_API_HASH"),
            Get("REELAY_LIBRARY") ?? "/library", Get("REELAY_DATA") ?? "/data",
            Get("REELAY_JELLYFIN_URL"), Get("REELAY_JELLYFIN_KEY"), Get("REELAY_PUBLIC_URL")?.TrimEnd('/'));
    }
}
