namespace Reelay.Core;

public sealed class JellyfinRefresher(ReelayOptions o, HttpClient http, TimeProvider time, ILogger<JellyfinRefresher> log) : BackgroundService
{
    private readonly object gate = new();
    private int pending;
    private DateTimeOffset lastChange;

    public int PendingChanges { get { lock (gate) return pending; } }

    public void Changed()
    {
        lock (gate) { pending++; lastChange = time.GetUtcNow(); }
    }

    public bool Due()
    {
        lock (gate) return pending > 0 && time.GetUtcNow() - lastChange >= TimeSpan.FromMinutes(2);
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        if (!Due()) return;
        var snapshot = PendingChanges;
        if (!string.IsNullOrEmpty(o.JellyfinUrl) && !string.IsNullOrEmpty(o.JellyfinKey))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, o.JellyfinUrl.TrimEnd('/') + "/Library/Refresh");
                req.Headers.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{o.JellyfinKey}\"");
                using var res = await http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode)
                {
                    // Jellyfin answered but refused (starting up, overloaded): keep pending, retry in 2 minutes.
                    // Exceptions (bad URL, unreachable) still reset below - a config error never succeeds.
                    log.LogWarning("Jellyfin refresh returned {Status}", (int)res.StatusCode);
                    lock (gate) lastChange = time.GetUtcNow();
                    return;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Jellyfin refresh failed");
            }
        }
        lock (gate) pending = Math.Max(0, pending - snapshot);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), time);
        while (await timer.WaitForNextTickAsync(stoppingToken)) await TickAsync(stoppingToken);
    }
}
