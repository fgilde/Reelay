using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Reelay.Tests;

public sealed class IngestTests : IDisposable
{
    const string A = "https://a.example/heat.mp4", B = "https://b.example/ronin.mp4";
    const long Id = 100;
    static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    readonly SqliteConnection conn = new("DataSource=:memory:");
    readonly string root = Path.Combine(Path.GetTempPath(), "reelay-in-" + Guid.NewGuid().ToString("N"));
    readonly FakeTimeProvider time = new(T0);
    readonly FakeProbe probe = new(A, B);
    readonly FakeGateway tg = new(P(40, $"Heat (1995) {A}"), P(42, $"Ronin (1998) {B}"), P(43, "hallo"));
    readonly ServiceProvider sp;
    readonly IServiceScope scope;
    readonly AppDb db;

    static Post P(int msg, string text, long chat = Id) => new(chat, msg, 7, "Bob", text, [], T0.AddMinutes(msg));

    public IngestTests()
    {
        conn.Open();
        Directory.CreateDirectory(root);
        var s = new ServiceCollection();
        s.AddDbContext<AppDb>(o => o.UseSqlite(conn));
        s.AddSingleton<ILinkProbe>(probe);
        s.AddSingleton(new LibraryWriter(root));
        s.AddSingleton(Fakes.Refresher());
        s.AddSingleton(new ReelayOptions("pw", 1, "h", root, "/data", null, null));
        s.AddScoped<PostProcessor>();
        s.AddSingleton<ITelegramGateway>(tg);
        s.AddSingleton<TimeProvider>(time);
        s.AddScoped<ChatService>();
        sp = s.BuildServiceProvider();
        scope = sp.CreateScope();
        db = scope.ServiceProvider.GetRequiredService<AppDb>();
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        scope.Dispose(); sp.Dispose(); conn.Dispose();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    ChatService Chats => scope.ServiceProvider.GetRequiredService<ChatService>();
    Ingest Ingest => new(sp.GetRequiredService<IServiceScopeFactory>(), tg);
    Task<Chat> Row() => db.Chats.AsNoTracking().SingleAsync(c => c.Id == Id);

    async Task Seed(bool subscribed, int lastSeen)
    {
        db.Chats.Add(new Chat { Id = Id, Name = "Filme", Subscribed = subscribed, LastSeenMessageId = lastSeen });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Subscribe_WithoutLegalNotice_Throws()
    {
        await Assert.ThrowsAsync<LegalNoticeNotAcceptedException>(() => Chats.SubscribeAsync(Id, 200, default));
        Assert.Empty(tg.HistoryCalls);
    }

    [Fact]
    public async Task Subscribe_Backfills_AndSetsLastSeen()
    {
        await Chats.AcceptLegalAsync();
        await Chats.SubscribeAsync(Id, 200, default);
        Assert.Equal([(Id, 0, 200)], tg.HistoryCalls);
        var row = await Row();
        Assert.True(row.Subscribed);
        Assert.Equal(43, row.LastSeenMessageId);
        Assert.Equal(2, await db.Items.CountAsync());
        Assert.Equal(T0, (await db.GetSettingsAsync()).LegalAcceptedAt);
    }

    [Fact]
    public async Task Subscribe_ZeroBackfill_NoHistoryCall()
    {
        await Chats.AcceptLegalAsync();
        await Chats.SubscribeAsync(Id, 0, default);
        Assert.Empty(tg.HistoryCalls);
        var row = await Row();
        Assert.True(row.Subscribed);
        Assert.Equal(0, row.LastSeenMessageId);
    }

    [Fact]
    public async Task Resubscribe_KeepsIgnored()
    {
        await Chats.AcceptLegalAsync();
        await Chats.SubscribeAsync(Id, 200, default);
        var heat = await db.Items.SingleAsync(i => i.Url == A);
        await scope.ServiceProvider.GetRequiredService<PostProcessor>().RemoveAsync(heat.Id, default);
        await Chats.UnsubscribeAsync(Id);
        await Chats.SubscribeAsync(Id, 200, default);
        var again = await db.Items.AsNoTracking().SingleAsync(i => i.Url == A);
        Assert.Equal(ItemStatus.Ignoriert, again.Status);
        Assert.Null(again.Folder);
        Assert.False(Directory.Exists(Path.Combine(root, "Heat (1995)")));
    }

    [Fact]
    public async Task Resubscribe_ZeroBackfill_ResetsLastSeen()
    {
        await Chats.AcceptLegalAsync();
        await Chats.SubscribeAsync(Id, 200, default);
        await Chats.UnsubscribeAsync(Id);
        await Chats.SubscribeAsync(Id, 0, default);
        Assert.Single(tg.HistoryCalls);
        var row = await Row();
        Assert.True(row.Subscribed);
        Assert.Equal(0, row.LastSeenMessageId);
    }

    [Fact]
    public async Task Handle_IgnoresUnsubscribedChat()
    {
        await Seed(subscribed: false, lastSeen: 0);
        await Ingest.HandleAsync(P(50, $"Heat (1995) {A}"), default);
        await Ingest.HandleAsync(P(51, $"Heat (1995) {A}", chat: 999), default);
        Assert.Equal(0, await db.Items.CountAsync());
        Assert.Equal(0, (await Row()).LastSeenMessageId);
    }

    [Fact]
    public async Task Handle_SubscribedChat_ProcessesAndSetsLastSeen()
    {
        await Seed(subscribed: true, lastSeen: 60);
        await Ingest.HandleAsync(P(50, $"Heat (1995) {A}"), default);
        Assert.Equal(1, await db.Items.CountAsync());
        Assert.Equal(60, (await Row()).LastSeenMessageId);
        await Ingest.HandleAsync(P(70, "hallo"), default);
        Assert.Equal(70, (await Row()).LastSeenMessageId);
    }

    [Fact]
    public async Task CatchUp_StartsAfterLastSeen()
    {
        await Seed(subscribed: true, lastSeen: 41);
        await Ingest.CatchUpAsync(default);
        Assert.Equal([(Id, 41, 1000)], tg.HistoryCalls);
        Assert.Equal(43, (await Row()).LastSeenMessageId);
        Assert.Equal(B, (await db.Items.SingleAsync()).Url);
    }

    [Fact]
    public async Task CatchUp_SkipsChatWithoutLastSeen()
    {
        await Seed(subscribed: true, lastSeen: 0);
        await Ingest.CatchUpAsync(default);
        Assert.Empty(tg.HistoryCalls);
    }

    [Fact]
    public async Task CatchUp_FailingPost_DoesNotBlockFollowing()
    {
        await Seed(subscribed: true, lastSeen: 1);
        probe.OnProbe = u => { if (u == A) throw new InvalidOperationException("boom"); };
        await Ingest.CatchUpAsync(default);
        Assert.Equal(43, (await Row()).LastSeenMessageId);
        Assert.Equal(B, (await db.Items.SingleAsync()).Url);
    }

    [Fact]
    public async Task Sync_Connected_CatchesUp_Disconnected_DoesNothing()
    {
        await Seed(subscribed: true, lastSeen: 41);
        tg.IsConnected = false;
        await Ingest.SyncAsync(default);
        Assert.Empty(tg.HistoryCalls);
        tg.IsConnected = true;
        await Ingest.SyncAsync(default);
        Assert.Equal([(Id, 41, 1000)], tg.HistoryCalls);
    }

    [Fact]
    public async Task CatchUp_Twice_NoDuplicates()
    {
        await Seed(subscribed: true, lastSeen: 1);
        await Ingest.CatchUpAsync(default);
        var count = await db.Items.CountAsync();
        Assert.Equal(2, count);
        await db.Chats.ExecuteUpdateAsync(c => c.SetProperty(x => x.LastSeenMessageId, 1));
        await Ingest.CatchUpAsync(default);
        Assert.Equal(count, await db.Items.CountAsync());
    }
}
