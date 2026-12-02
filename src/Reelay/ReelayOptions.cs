using System.Text.Json;

public sealed class ReelayConfigException(string message) : Exception(message);

// One shared instance. The editable values can change at runtime (Einstellungen page), so consumers read them on use.
public sealed record ReelayOptions(
    string Password, int? TgApiId, string? TgApiHash, string Library, string Data,
    string? JellyfinUrl, string? JellyfinKey, string? PublicUrl = null)
{
    // environment variables the Einstellungen page can override; stored in <data>/settings.json, which wins over the env
    public static readonly string[] Editable =
        ["REELAY_PASSWORD", "REELAY_TG_API_ID", "REELAY_TG_API_HASH", "REELAY_JELLYFIN_URL", "REELAY_JELLYFIN_KEY", "REELAY_PUBLIC_URL"];

    public string Password { get; set; } = Password;
    public int? TgApiId { get; set; } = TgApiId;
    public string? TgApiHash { get; set; } = TgApiHash;
    public string? JellyfinUrl { get; set; } = JellyfinUrl;
    public string? JellyfinKey { get; set; } = JellyfinKey;
    public string? PublicUrl { get; set; } = PublicUrl;

    // signs /stream links (TelegramStream); null = Password
    public string? StreamSecret { get; init; }

    public static ReelayOptions FromEnvironment(IReadOnlyDictionary<string, string?> env)
    {
        string? Get(string k) => env.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        int? apiId = null;
        if (Get("REELAY_TG_API_ID") is { } id)
            apiId = int.TryParse(id, out var n) ? n : throw new ReelayConfigException("REELAY_TG_API_ID must be a number");

        return new(Get("REELAY_PASSWORD") ?? throw new ReelayConfigException("REELAY_PASSWORD is required"),
            apiId, Get("REELAY_TG_API_HASH"),
            Get("REELAY_LIBRARY") ?? "/library", Get("REELAY_DATA") ?? "/data",
            Get("REELAY_JELLYFIN_URL"), Get("REELAY_JELLYFIN_KEY"), Get("REELAY_PUBLIC_URL")?.TrimEnd('/'));
    }

    public static Dictionary<string, string?> ProcessEnvironment() =>
        Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value);

    public static string OverridesPath(string data) => Path.Combine(data, "settings.json");

    // env with the values saved on the Einstellungen page laid over it
    public static Dictionary<string, string?> WithOverrides(IReadOnlyDictionary<string, string?> env)
    {
        var merged = new Dictionary<string, string?>(env);
        var path = OverridesPath(env.TryGetValue("REELAY_DATA", out var d) && !string.IsNullOrWhiteSpace(d) ? d.Trim() : "/data");
        if (File.Exists(path))
            foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(path)) ?? [])
                if (Editable.Contains(k)) merged[k] = v;
        return merged;
    }

    // validates the edited values like the env, keeps those differing from the env in settings.json and applies them live
    public void Save(IReadOnlyDictionary<string, string?> env, IReadOnlyDictionary<string, string?> edited)
    {
        var merged = new Dictionary<string, string?>(env);
        foreach (var k in Editable) merged[k] = edited.GetValueOrDefault(k);
        var next = FromEnvironment(merged); // throws ReelayConfigException on invalid input
        var overrides = Editable.Where(k => (edited.GetValueOrDefault(k)?.Trim() ?? "") != (env.GetValueOrDefault(k)?.Trim() ?? ""))
            .ToDictionary(k => k, k => edited.GetValueOrDefault(k)?.Trim());
        Directory.CreateDirectory(Data);
        File.WriteAllText(OverridesPath(Data), JsonSerializer.Serialize(overrides));
        (Password, TgApiId, TgApiHash, JellyfinUrl, JellyfinKey, PublicUrl) =
            (next.Password, next.TgApiId, next.TgApiHash, next.JellyfinUrl, next.JellyfinKey, next.PublicUrl);
    }
}
