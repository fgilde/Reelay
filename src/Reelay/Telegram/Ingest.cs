using Microsoft.EntityFrameworkCore;
using Reelay.Core;
using Reelay.Data;

namespace Reelay.Telegram;

public sealed class LegalNoticeNotAcceptedException() : Exception("Der Rechtshinweis wurde noch nicht bestätigt.");

public sealed class Ingest(IServiceScopeFactory scopes, ITelegramGateway tg, ILogger<Ingest>? log = null) : BackgroundService
{
    // ponytail: one global lock serializes live posts, catch-up and backfill; per-chat locks if throughput ever matters
    internal static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task CatchUpAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { await CatchUpLockedAsync(ct); }
        finally { Gate.Release(); }
    }

    // One round of the 5-minute loop: resume the session if it dropped, then catch up. Gate is held across both,
    // so live posts arriving right after the (re)connect can't move LastSeen past the downtime gap first.
    internal async Task SyncAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            // InitAsync is a no-op without a session file or while a UI login is pending
            if (!tg.IsConnected && tg is WTelegramGateway w) await w.InitAsync(ct);
            if (tg.IsConnected) await CatchUpLockedAsync(ct);
        }
        finally { Gate.Release(); }
    }

    // caller holds Gate
    async Task CatchUpLockedAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        // ponytail: chats with LastSeen 0 are skipped. Subscribing with backfill 0 leaves LastSeen 0 until the
        // first live post; catching up from 0 would import 1000 old posts, contradicting "0 = nur neue".
        // Cost: posts during a downtime before that first live post are missed.
        var ids = await scope.ServiceProvider.GetRequiredService<AppDb>().Chats
            .Where(c => c.Subscribed && c.LastSeenMessageId > 0).Select(c => c.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            using var chatScope = scopes.CreateScope();
            var db = chatScope.ServiceProvider.GetRequiredService<AppDb>();
            try
            {
                var chat = await db.Chats.SingleAsync(c => c.Id == id, ct);
                var posts = await tg.HistoryAsync(id, chat.LastSeenMessageId, 1000, ct);
                await ProcessAsync(chatScope.ServiceProvider.GetRequiredService<PostProcessor>(), db, chat, posts, ct, log);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log?.LogError(ex, "Catch-up failed for chat {Chat}", id);
            }
        }
    }

    public async Task HandleAsync(Post p, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            var chat = await db.Chats.FindAsync([p.ChatId], ct);
            if (chat is not { Subscribed: true }) return;
            await ProcessAsync(scope.ServiceProvider.GetRequiredService<PostProcessor>(), db, chat, [p], ct, log);
        }
        finally { Gate.Release(); }
    }

    // posts oldest first; caller holds Gate. A failing post is logged and skipped, so it can't block the chat forever.
    internal static async Task ProcessAsync(PostProcessor proc, AppDb db, Chat chat, IEnumerable<Post> posts, CancellationToken ct, ILogger? log = null)
    {
        foreach (var p in posts)
        {
            try { await proc.ProcessAsync(p, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log?.LogError(ex, "Processing post {Chat}/{Message} failed, skipped", p.ChatId, p.MessageId);
                // drop the post's half-made changes: they must neither be saved nor break the next SaveChanges
                foreach (var e in db.ChangeTracker.Entries().Where(e => e.Entity != chat && e.State != EntityState.Unchanged).ToList())
                    e.State = EntityState.Detached;
            }
            chat.LastSeenMessageId = Math.Max(chat.LastSeenMessageId, p.MessageId);
            await db.SaveChangesAsync(ct);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        async Task OnPost(Post p)
        {
            try { await HandleAsync(p, stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log?.LogError(ex, "Processing post {Chat}/{Message} failed", p.ChatId, p.MessageId);
            }
        }

        tg.PostReceived += OnPost;
        try
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<PostProcessor>().ResyncAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { log?.LogError(ex, "Resync of written films failed"); }

            // reconnects a dropped session and catches up (also after a later UI login); WTelegram alone gives up
            // after MaxAutoReconnects and only catches up at process start
            while (true)
            {
                try { await SyncAsync(stoppingToken); }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { log?.LogError(ex, "Telegram sync failed"); }
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { tg.PostReceived -= OnPost; }
    }
}

public sealed class ChatService(AppDb db, ITelegramGateway tg, PostProcessor proc, TimeProvider time, ILogger<ChatService>? log = null)
{
    public async Task AcceptLegalAsync()
    {
        var s = await db.GetSettingsAsync();
        s.LegalAcceptedAt ??= time.GetUtcNow();
        await db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<(TgChat Chat, bool Subscribed)>> ListAsync(CancellationToken ct)
    {
        var chats = await tg.ListChatsAsync(ct);
        var rows = await db.Chats.ToDictionaryAsync(c => c.Id, ct);
        foreach (var c in chats)
        {
            if (!rows.TryGetValue(c.Id, out var row)) db.Chats.Add(row = rows[c.Id] = new Chat { Id = c.Id });
            row.Name = c.Name; row.Type = c.Type;
        }
        await db.SaveChangesAsync(ct);
        return chats.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => (c, rows[c.Id].Subscribed)).ToList();
    }

    public async Task SubscribeAsync(long chatId, int backfill, CancellationToken ct)
    {
        if ((await db.GetSettingsAsync()).LegalAcceptedAt is null) throw new LegalNoticeNotAcceptedException();
        await Ingest.Gate.WaitAsync(ct);
        try
        {
            var chat = await db.Chats.FindAsync([chatId], ct);
            if (chat is not null) await db.Entry(chat).ReloadAsync(ct); // long-lived UI scope; Ingest may have moved LastSeen
            else
            {
                var tc = (await tg.ListChatsAsync(ct)).FirstOrDefault(c => c.Id == chatId);
                db.Chats.Add(chat = new Chat { Id = chatId, Name = tc?.Name ?? "", Type = tc?.Type ?? "" });
            }
            chat.Subscribed = true;
            // backfill 0 = only new posts: CatchUp skips LastSeen 0, so the unsubscribed gap is not imported
            if (backfill == 0) chat.LastSeenMessageId = 0;
            await db.SaveChangesAsync(ct);
            if (backfill > 0) await Ingest.ProcessAsync(proc, db, chat, await tg.HistoryAsync(chatId, 0, backfill, ct), ct, log);
        }
        finally { Ingest.Gate.Release(); }
    }

    public async Task UnsubscribeAsync(long chatId)
    {
        var chat = await db.Chats.FindAsync(chatId);
        if (chat is null) return;
        chat.Subscribed = false;
        await db.SaveChangesAsync();
    }
}
