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

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask; // filled in by Task 6
}
