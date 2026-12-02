using TL;
using WTelegram;

namespace Reelay.Telegram;

public sealed class WTelegramGateway : ITelegramGateway, IDisposable
{
    readonly ReelayOptions o;
    readonly ILogger<WTelegramGateway> log;
    readonly string session;
    readonly SemaphoreSlim gate = new(1, 1);
    Client? client;
    UpdateManager? updates;
    string? next;
    Dictionary<long, ChatBase> chats = [];

    public WTelegramGateway(ReelayOptions o, ILogger<WTelegramGateway> log)
    {
        this.o = o; this.log = log;
        session = Path.Combine(o.Data, "telegram.session");
        Helpers.Log = (lvl, s) => { if (lvl >= 3) log.Log((LogLevel)lvl, "{Msg}", s); };
    }

    // Disconnected: WTelegram gave up auto-reconnecting; Ingest's loop then resumes the session via InitAsync
    public bool IsConnected => client is { User: not null, Disconnected: false };
    public string? AccountName { get; private set; }
    public event Func<Post, Task>? PostReceived;

    // Resumes an existing session without prompting; no session → stays disconnected, no network.
    // Called again by Ingest every 5 minutes while disconnected.
    public async Task InitAsync(CancellationToken ct)
    {
        if (!File.Exists(session)) return;
        await gate.WaitAsync(ct);
        try
        {
            if (IsConnected || next is not null) return; // never interfere with a login pending in the UI
            Reset(); // dispose a dropped client before resuming
            var c = NewClient(resume: true);
            await c.LoginUserIfNeeded(reloginOnFailedResume: false).WaitAsync(TimeSpan.FromSeconds(30), ct);
            LoggedIn();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Telegram session could not be resumed");
            Reset();
        }
        finally { gate.Release(); }
    }

    public async Task<string?> LoginAsync(string? value, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (IsConnected) return null;
            // "" while a code is pending asks Telegram to resend it another way (SMS or call)
            if (value is null || (string.IsNullOrWhiteSpace(value) && next != "verification_code")) return next ?? "phone_number";
            if (next is null)
            {
                Reset();
                try { NewClient(); }
                catch (Exception ex) { log.LogWarning(ex, "Unreadable Telegram session, starting fresh"); Reset(); File.Delete(session); NewClient(); }
            }
            try { next = await client!.Login(value.Trim()); }
            catch { Reset(); throw; }
            if (next is null) { LoggedIn(); return null; }
            if (next is "verification_code" or "password") return next;
            Reset();
            throw new InvalidOperationException("Für diese Telefonnummer existiert kein nutzbares Telegram-Konto.");
        }
        finally { gate.Release(); }
    }

    public async Task LogoutAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (IsConnected)
                try { await client!.Auth_LogOut(); }
                catch (Exception ex) { log.LogWarning(ex, "Telegram logout failed"); }
            Reset();
            File.Delete(session);
        }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<TgChat>> ListChatsAsync(CancellationToken ct)
    {
        chats = (await Connected().Messages_GetAllChats()).chats;
        return chats.Values.Where(c => c.IsActive && c is Channel or TL.Chat)
            .Select(c => new TgChat(c.ID, c.Title, c is Channel { IsChannel: true } ? "Kanal" : "Gruppe",
                (c switch { Channel ch => ch.participants_count, TL.Chat g => g.participants_count, _ => 0 }) is > 0 and var n ? n : null))
            .ToList();
    }

    public async Task<IReadOnlyList<Post>> HistoryAsync(long chatId, int afterMessageId, int limit, CancellationToken ct)
    {
        var c = Connected();
        if (!chats.TryGetValue(chatId, out var chat))
        {
            chats = (await c.Messages_GetAllChats()).chats;
            if (!chats.TryGetValue(chatId, out chat))
                throw new InvalidOperationException("Chat nicht gefunden – evtl. verlassen.");
        }
        var result = new List<Post>();
        var offset = 0;
        while (result.Count < limit)
        {
            ct.ThrowIfCancellationRequested();
            // newest first; Telegram caps a page at 100
            var page = await c.Messages_GetHistory(chat, offset_id: offset, limit: Math.Min(100, limit - result.Count), min_id: afterMessageId);
            if (page.Messages.Length == 0) break;
            result.AddRange(page.Messages.OfType<Message>().Select(m => ToPost(m, page.UserOrChat)));
            offset = page.Messages[^1].ID;
        }
        result.Reverse();
        return result;
    }

    // diagnostics: raw structure of messages [fromId, fromId+count), to see where a channel hides its links
    public async Task<string> RawAsync(long chatId, int fromId, int count)
    {
        var c = Connected();
        if (!chats.TryGetValue(chatId, out var chat)) chats = (await c.Messages_GetAllChats()).chats;
        if (!chats.TryGetValue(chatId, out chat)) return "chat not found";
        var ids = Enumerable.Range(fromId, Math.Clamp(count, 1, 100)).Select(i => (InputMessage)new InputMessageID { id = i }).ToArray();
        var r = chat is Channel ch ? await c.Channels_GetMessages(ch, ids) : await c.Messages_GetMessages(ids);
        var sb = new System.Text.StringBuilder();
        foreach (var mb in r.Messages)
        {
            sb.AppendLine($"=== #{mb.ID} {mb.GetType().Name}");
            if (mb is not Message m) continue;
            sb.AppendLine($"grouped={m.grouped_id} reply_to={(m.reply_to as MessageReplyHeader)?.reply_to_msg_id} media={m.media?.GetType().Name} date={m.date:u}");
            switch (m.media)
            {
                case MessageMediaDocument { document: Document d }: sb.AppendLine($"doc mime={d.mime_type} size={d.size} name={d.Filename}"); break;
                case MessageMediaWebPage { webpage: var w }: sb.AppendLine($"webpage {w.GetType().Name} {(w as WebPage)?.url}"); break;
            }
            sb.AppendLine("text: " + m.message);
            foreach (var e in m.entities ?? [])
                sb.AppendLine($"entity {e.GetType().Name} {(e as MessageEntityTextUrl)?.url} [{(m.message ?? "").Substring(Math.Min(e.offset, (m.message ?? "").Length), Math.Max(0, Math.Min(e.length, (m.message ?? "").Length - e.offset)))}]");
            if (m.reply_markup is ReplyInlineMarkup rim)
                foreach (var b in rim.rows.SelectMany(row => row.buttons))
                    sb.AppendLine($"button {b.type?.GetType().Name} '{b.text}' {(b.type as InlineButtonTypeUrl)?.url}");
        }
        return sb.ToString();
    }

    public void Dispose() => Reset();

    Client NewClient(bool resume = false)
    {
        client = new Client(key => key switch
        {
            "api_id" => o.TgApiId.ToString(),
            "api_hash" => o.TgApiHash,
            "session_pathname" => session,
            "user_id" => "-1", // accept whichever user the session belongs to
            // null would make WTelegram fall back to a console prompt; an unauthorized session must just fail
            "phone_number" when resume => throw new InvalidOperationException("Telegram session is not authorized"),
            _ => null,
        });
        updates = client.WithUpdateManager(OnUpdate);
        return client;
    }

    void LoggedIn()
    {
        AccountName = Name(client!.User);
        log.LogInformation("Telegram connected as {Account}", AccountName);
    }

    void Reset()
    {
        client?.Dispose();
        client = null; updates = null; next = null; AccountName = null; chats = [];
    }

    static string Name(User u) => u.MainUsername is { Length: > 0 } n ? "@" + n : $"{u.first_name} {u.last_name}".Trim();

    Client Connected() => client is { User: not null } c ? c : throw new InvalidOperationException("Telegram ist nicht verbunden.");

    async Task OnUpdate(Update update)
    {
        // DMs (PeerUser) are never subscribable chats
        if (update is UpdateNewMessage { message: Message { peer_id: PeerChat or PeerChannel } m } && PostReceived is { } h && updates is { } u)
            await h(ToPost(m, u.UserOrChat));
    }

    Post ToPost(Message m, Func<Peer, IPeerInfo?> resolve)
    {
        var chatId = m.peer_id.ID;
        var sender = m.From ?? m.Peer;
        var name = resolve(sender) switch
        {
            User u => Name(u),
            ChatBase c => c.Title,
            _ => chats.TryGetValue(chatId, out var c) ? c.Title : "",
        };
        var urls = (m.entities ?? []).OfType<MessageEntityTextUrl>().Select(e => e.url).ToList();
        if (m.media is MessageMediaWebPage { webpage: WebPage wp }) urls.Add(wp.url);
        return new Post(chatId, m.id, sender.ID, name, m.message ?? "", urls,
            new DateTimeOffset(DateTime.SpecifyKind(m.date, DateTimeKind.Utc)));
    }
}
