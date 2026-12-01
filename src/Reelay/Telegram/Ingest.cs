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
        try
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
                    await ProcessAsync(chatScope.ServiceProvider.GetRequiredService<PostProcessor>(), db, chat, posts, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log?.LogError(ex, "Catch-up failed for chat {Chat}", id);
                }
            }
        }
        finally { Gate.Release(); }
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
            await ProcessAsync(scope.ServiceProvider.GetRequiredService<PostProcessor>(), db, chat, [p], ct);
        }
        finally { Gate.Release(); }
    }

    // posts oldest first; caller holds Gate
    internal static async Task ProcessAsync(PostProcessor proc, AppDb db, Chat chat, IEnumerable<Post> posts, CancellationToken ct)
    {
        foreach (var p in posts)
        {
            await proc.ProcessAsync(p, ct);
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
            if (tg is WTelegramGateway w) await w.InitAsync(stoppingToken);
            try { if (tg.IsConnected) await CatchUpAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { log?.LogError(ex, "Catch-up failed"); }
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { tg.PostReceived -= OnPost; }
    }
}

public sealed class ChatService(AppDb db, ITelegramGateway tg, PostProcessor proc, TimeProvider time)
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
            if (backfill > 0) await Ingest.ProcessAsync(proc, db, chat, await tg.HistoryAsync(chatId, 0, backfill, ct), ct);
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
