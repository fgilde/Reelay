using Microsoft.EntityFrameworkCore;
using Reelay.Data;
using Reelay.Telegram;

namespace Reelay.Core;

public sealed class LinkChecker(AppDb db, ILinkProbe probe, LibraryWriter writer, JellyfinRefresher refresh, ILogger<LinkChecker>? log = null)
{
    public async Task CheckAllAsync(DateTimeOffset now, CancellationToken ct)
    {
        var ids = await db.Items.Where(i => i.Status == ItemStatus.Angelegt).OrderBy(i => i.Id).Select(i => i.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            // ponytail: holds Ingest.Gate during the HTTP probes of one item (live posts wait up to ~minutes);
            // probe outside the gate and re-check before saving if that ever hurts
            await Ingest.Gate.WaitAsync(ct);
            try
            {
                // fresh state: Ingest or a UI action may have changed or removed it since the id list was read
                var item = await db.Items.FindAsync([id], ct);
                if (item is null) continue;
                await db.Entry(item).ReloadAsync(ct);
                if (item.Status != ItemStatus.Angelegt) continue;
                await CheckAsync(item, now, ct);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log?.LogError(ex, "Link check failed for item {Id}", id);
            }
            finally { Ingest.Gate.Release(); }
        }
    }

    private async Task CheckAsync(Item item, DateTimeOffset now, CancellationToken ct)
    {
        if (item.Title is null || item.Year is not int year)
        {
            log?.LogWarning("Skipping item {Id} without title/year", item.Id);
            return;
        }
        item.LastChecked = now;
        if (await probe.IsDirectMediaAsync(item.Url, ct)) { item.Failures = 0; return; }
        if (++item.Failures < 3) return;

        var alts = item.AlternativeUrls.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        string? alive = null;
        foreach (var a in alts)
            if (await probe.IsDirectMediaAsync(a, ct)) { alive = a; break; }

        if (alive is not null)
        {
            alts.Remove(alive);
            item.Folder = writer.Write(item.Title, year, alive, item.PostText, item.TmdbId);
            item.Url = alive;
            item.AlternativeUrls = string.Join('\n', alts);
            item.Failures = 0;
        }
        else
        {
            if (item.Folder is not null) writer.Delete(item.Folder);
            item.Folder = null;
            item.Status = ItemStatus.Tot;
            refresh.Changed();
        }
    }
}

public sealed class LinkCheckService(IServiceScopeFactory scopes, TimeProvider time, ILogger<LinkCheckService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(10), time, ct);
            while (true)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var s = await scope.ServiceProvider.GetRequiredService<AppDb>().GetSettingsAsync();
                    if (s.LinkCheckEnabled) await scope.ServiceProvider.GetRequiredService<LinkChecker>().CheckAllAsync(time.GetUtcNow(), ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "Link check failed"); }
                await Task.Delay(TimeSpan.FromHours(24), time, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
