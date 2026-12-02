using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Reelay.Data;
using Reelay.Telegram;

namespace Reelay.Core;

public sealed partial class PostProcessor(AppDb db, ILinkProbe probe, LibraryWriter writer, JellyfinRefresher refresh, ReelayOptions o)
{
    public async Task ProcessAsync(Post post, CancellationToken ct)
    {
        var urls = PostParser.Urls(post.Text, post.EntityUrls);
        // a video file in Telegram itself is streamed by Reelay (/stream), which needs the address Jellyfin reaches it at
        var stream = post.Video is not null && o.PublicUrl is not null ? TelegramStream.Url(o, post.ChatId, post.MessageId) : null;
        if (urls.Count == 0 && stream is null) return;
        if (await db.Items.AnyAsync(i => i.ChatId == post.ChatId && i.MessageId == post.MessageId, ct)) return;

        var direct = stream is null ? new List<string>() : [stream];
        foreach (var u in urls)
        {
            if (await probe.IsDirectMediaAsync(u, ct)) direct.Add(u);
            else db.Items.Add(New(post, u, ItemStatus.KeinLink));
        }

        if (direct.Count > 0)
        {
            // video without caption: "Heat - 1995.mp4" carries title and year too
            var (title, year) = PostParser.TitleAndYear(post.Text.Trim().Length > 0 || post.Video is null
                ? post.Text : Path.GetFileNameWithoutExtension(post.Video));
            var item = New(post, direct[0], ItemStatus.Pruefen);
            item.AlternativeUrls = string.Join('\n', direct.Skip(1));
            item.Title = title; item.Year = year;
            item.TmdbId = await TmdbIdAsync(post.ChatId, post.MessageId, urls, ct);

            if (!string.IsNullOrWhiteSpace(title) && year is int y)
            {
                var folder = LibraryWriter.SafeName(title, y);
                var matches = await db.Items.Where(i => (i.Status == ItemStatus.Angelegt || i.Status == ItemStatus.Ignoriert)
                    && ((i.Title == title && i.Year == y) || i.Folder == folder)).ToListAsync(ct);
                var existing = matches.FirstOrDefault(i => i.Status == ItemStatus.Angelegt) ?? matches.FirstOrDefault();
                if (existing is not null)
                {
                    if (existing.Status == ItemStatus.Angelegt)
                    {
                        var old = existing.Url;
                        var newer = direct[0] != old && post.Date >= existing.Created;
                        if (newer) { existing.Url = direct[0]; existing.Created = post.Date; }
                        var alts = (newer ? new[] { old } : [])
                            .Concat(Split(existing.AlternativeUrls)).Concat(direct)
                            .Where(a => a != existing.Url).Distinct();
                        existing.AlternativeUrls = string.Join('\n', alts);
                        existing.TmdbId ??= item.TmdbId;
                        if (newer) { writer.Write(title, y, existing.Url, post.Text, existing.TmdbId); refresh.Changed(); }
                        await db.SaveChangesAsync(ct);
                    }
                    return;
                }
                item.Folder = writer.Write(title, y, item.Url, post.Text, item.TmdbId);
                item.Status = ItemStatus.Angelegt;
                refresh.Changed();
            }
            db.Items.Add(item);
        }
        await db.SaveChangesAsync(ct);
    }

    public Task ConfirmAsync(int itemId, string title, int year, CancellationToken ct) => LockedAsync(itemId, ct, item =>
    {
        var folder = LibraryWriter.SafeName(title, year);
        if (item.Folder is not null && item.Folder != folder) writer.Delete(item.Folder);
        item.Title = title; item.Year = year;
        // ponytail: no merge when another Angelegt item owns the same folder; the writer just overwrites
        item.Folder = writer.Write(title, year, item.Url, item.PostText, item.TmdbId);
        item.Status = ItemStatus.Angelegt;
        refresh.Changed();
    });

    // Brings written films in line with the current settings: re-signs Telegram stream links (secret, public URL)
    // and fills in TMDb ids. Runs at startup and after the Einstellungen are saved.
    public async Task ResyncAsync(CancellationToken ct)
    {
        await Ingest.Gate.WaitAsync(ct);
        try
        {
            var changed = false;
            foreach (var item in await db.Items.Where(i => i.Status == ItemStatus.Angelegt).ToListAsync(ct))
            {
                if (item.Title is null || item.Year is not int year) continue;
                var url = o.PublicUrl is not null && Regex.IsMatch(item.Url, $@"^https?://[^?]+/stream/{item.ChatId}/{item.MessageId}\?k=")
                    ? TelegramStream.Url(o, item.ChatId, item.MessageId) : item.Url;
                var tmdb = item.TmdbId ?? await TmdbIdAsync(item.ChatId, item.MessageId, [item.Url], ct);
                if (url == item.Url && tmdb == item.TmdbId) continue;
                (item.Url, item.TmdbId) = (url, tmdb);
                item.Folder = writer.Write(item.Title, year, url, item.PostText, tmdb);
                changed = true;
            }
            if (changed) { await db.SaveChangesAsync(ct); refresh.Changed(); }
        }
        finally { Ingest.Gate.Release(); }
    }

    // TMDb movie link of the post itself, else of the info post just before it: channels often post
    // "info, video, poster" as separate messages.
    // ponytail: fixed window of 3 messages, no title comparison; compare titles if a channel ever interleaves films
    private async Task<int?> TmdbIdAsync(long chatId, int messageId, IEnumerable<string> own, CancellationToken ct)
    {
        var before = await db.Items.Where(i => i.ChatId == chatId && i.MessageId < messageId && i.MessageId >= messageId - 3)
            .OrderByDescending(i => i.MessageId).Select(i => i.Url).ToListAsync(ct);
        return own.Concat(before).Select(u => TmdbMovie().Match(u)).FirstOrDefault(m => m.Success) is { } m
            ? int.Parse(m.Groups[1].Value) : null;
    }

    [GeneratedRegex(@"^https?://(?:www\.)?themoviedb\.org/movie/(\d+)")] private static partial Regex TmdbMovie();

    public Task IgnoreAsync(int itemId, CancellationToken ct) => LockedAsync(itemId, ct, item => item.Status = ItemStatus.Ignoriert);

    public Task RemoveAsync(int itemId, CancellationToken ct) => LockedAsync(itemId, ct, item =>
    {
        if (item.Folder is not null) { writer.Delete(item.Folder); item.Folder = null; refresh.Changed(); }
        item.Status = ItemStatus.Ignoriert;
    });

    // UI actions serialize with Ingest and LinkChecker. Never call these while holding Ingest.Gate (SemaphoreSlim is
    // not reentrant); ProcessAsync runs under the caller's gate and so must not take it.
    private async Task LockedAsync(int itemId, CancellationToken ct, Action<Item> act)
    {
        await Ingest.Gate.WaitAsync(ct);
        try
        {
            var item = await db.Items.FindAsync([itemId], ct); // callers use a fresh scope, so this reads current state
            if (item is null) return;
            act(item);
            await db.SaveChangesAsync(ct);
        }
        finally { Ingest.Gate.Release(); }
    }

    private static Item New(Post p, string url, ItemStatus status) => new()
    {
        ChatId = p.ChatId, MessageId = p.MessageId, SenderId = p.SenderId, SenderName = p.SenderName,
        Url = url, Status = status, Created = p.Date,
        PostText = p.Text.Length <= 2000 ? p.Text : p.Text[..(char.IsHighSurrogate(p.Text[1999]) ? 1999 : 2000)],
    };

    private static IEnumerable<string> Split(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
