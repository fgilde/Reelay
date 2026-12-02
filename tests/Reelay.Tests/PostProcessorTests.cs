using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Reelay.Tests;

public sealed class PostProcessorTests : IDisposable
{
    const string A = "https://a.example/heat.mp4", B = "https://b.example/heat.mkv", C = "https://c.example/x.mp4";
    const string Yt = "https://youtube.com/watch?v=1";
    readonly SqliteConnection conn = new("DataSource=:memory:");
    readonly string root = Path.Combine(Path.GetTempPath(), "reelay-pp-" + Guid.NewGuid().ToString("N"));
    readonly AppDb db;
    readonly JellyfinRefresher refresh = Fakes.Refresher();
    readonly PostProcessor pp;
    static readonly ReelayOptions Opt = new("pw", 1, "h", "/library", "/data", null, null, "http://reelay:8080") { StreamSecret = "s" };

    public PostProcessorTests()
    {
        conn.Open();
        db = new AppDb(new DbContextOptionsBuilder<AppDb>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        Directory.CreateDirectory(root);
        pp = new PostProcessor(db, new FakeProbe(A, B, C), new LibraryWriter(root), refresh, Opt);
    }

    public void Dispose()
    {
        db.Dispose(); conn.Dispose();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    static Post P(string text, long chat = 1, int msg = 1, int day = 0) => new(chat, msg, 7, "Bob", text, [], T0.AddDays(day));

    [Fact]
    public async Task TitleAndYear_CreatesFiles()
    {
        await pp.ProcessAsync(P($"Heat (1995) {A}"), default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(ItemStatus.Angelegt, i.Status);
        Assert.Equal("Heat (1995)", i.Folder);
        Assert.True(File.Exists(Path.Combine(root, "Heat (1995)", "Heat (1995).strm")));
        Assert.Equal(1, refresh.PendingChanges);
        Assert.Equal("Bob", i.SenderName);
    }

    [Fact]
    public async Task NoYear_IsPruefen_NoFiles()
    {
        await pp.ProcessAsync(P($"Heat {A}"), default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(ItemStatus.Pruefen, i.Status);
        Assert.Null(i.Folder);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task NonDirectUrl_IsKeinLink()
    {
        await pp.ProcessAsync(P($"Heat (1995) {Yt}"), default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(ItemStatus.KeinLink, i.Status);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task SeveralDirect_FirstIsUrl_RestAlternatives()
    {
        await pp.ProcessAsync(P($"Heat {A} {B}"), default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(A, i.Url);
        Assert.Equal(B, i.AlternativeUrls);
    }

    [Fact]
    public async Task SameTitleYear_UpdatesExisting()
    {
        await pp.ProcessAsync(P($"Heat (1995) {A}", chat: 1), default);
        await pp.ProcessAsync(P($"Heat (1995) {B}", chat: 2, day: 1), default);
        var i = await db.Items.SingleAsync(x => x.Status == ItemStatus.Angelegt);
        Assert.Equal(1, await db.Items.CountAsync(x => x.Status == ItemStatus.Angelegt));
        Assert.Equal(B, i.Url);
        Assert.StartsWith(A, i.AlternativeUrls);
        Assert.Contains(B, File.ReadAllText(Path.Combine(root, "Heat (1995)", "Heat (1995).strm")));
    }

    [Fact]
    public async Task Reprocess_KeepsIgnored()
    {
        var post = P($"Heat (1995) {A}");
        await pp.ProcessAsync(post, default);
        await pp.RemoveAsync((await db.Items.SingleAsync()).Id, default);
        await pp.ProcessAsync(post, default);
        Assert.Equal(ItemStatus.Ignoriert, (await db.Items.SingleAsync()).Status);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task Confirm_FromPruefen_CreatesFiles()
    {
        await pp.ProcessAsync(P($"Heat {A}"), default);
        var id = (await db.Items.SingleAsync()).Id;
        await pp.ConfirmAsync(id, "Heat", 1995, default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(ItemStatus.Angelegt, i.Status);
        Assert.Equal("Heat (1995)", i.Folder);
        Assert.True(File.Exists(Path.Combine(root, "Heat (1995)", "Heat (1995).strm")));
    }

    [Fact]
    public async Task Confirm_RenamesFolder()
    {
        await pp.ProcessAsync(P($"Heat (1995) {A}"), default);
        await pp.ConfirmAsync((await db.Items.SingleAsync()).Id, "Heat", 1996, default);
        Assert.False(Directory.Exists(Path.Combine(root, "Heat (1995)")));
        Assert.True(Directory.Exists(Path.Combine(root, "Heat (1996)")));
        Assert.Equal("Heat (1996)", (await db.Items.SingleAsync()).Folder);
    }

    [Fact]
    public async Task Remove_DeletesFolder()
    {
        await pp.ProcessAsync(P($"Heat (1995) {A}"), default);
        await pp.RemoveAsync((await db.Items.SingleAsync()).Id, default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(ItemStatus.Ignoriert, i.Status);
        Assert.Null(i.Folder);
        Assert.False(Directory.Exists(Path.Combine(root, "Heat (1995)")));
    }

    [Fact]
    public async Task MergedPost_Reprocess_AfterRemove_StaysRemoved()
    {
        await pp.ProcessAsync(P($"Heat (1995) {A}", chat: 1), default);
        var post2 = P($"Heat (1995) {B}", chat: 2, day: 1);
        await pp.ProcessAsync(post2, default);
        await pp.RemoveAsync((await db.Items.SingleAsync()).Id, default);
        await pp.ProcessAsync(post2, default);
        Assert.Equal(0, await db.Items.CountAsync(x => x.Status == ItemStatus.Angelegt));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task OlderPost_DoesNotOverrideNewerUrl()
    {
        await pp.ProcessAsync(P($"Heat (1995) {A}", chat: 1, day: 1), default);
        await pp.ProcessAsync(P($"Heat (1995) {C}", chat: 3, day: 3), default);
        await pp.ProcessAsync(P($"Heat (1995) {B}", chat: 2, day: 2), default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(C, i.Url);
        Assert.Contains(B, i.AlternativeUrls);
        Assert.Contains(C, File.ReadAllText(Path.Combine(root, "Heat (1995)", "Heat (1995).strm")));
    }

    static Post Video(string caption, string file, int msg = 5) => new(1, msg, 7, "Bob", caption, [], T0, file);

    [Fact]
    public async Task TelegramVideo_StreamedFromReelay_TitleFromCaption()
    {
        await pp.ProcessAsync(Video("Blade Runner 2049 - 2017", "x.mp4"), default);
        var i = await db.Items.SingleAsync();
        Assert.Equal(ItemStatus.Angelegt, i.Status);
        Assert.Equal(("Blade Runner 2049", 2017), (i.Title, i.Year));
        Assert.Equal($"http://reelay:8080/stream/1/5?k={TelegramStream.Key("s", 1, 5)}", i.Url);
        Assert.Equal(i.Url, File.ReadAllText(Path.Combine(root, "Blade Runner 2049 (2017)", "Blade Runner 2049 (2017).strm")));
    }

    [Fact]
    public async Task TelegramVideo_WithoutCaption_TitleFromFileName()
    {
        await pp.ProcessAsync(Video("", "Heat - 1995.mp4"), default);
        Assert.Equal(("Heat", 1995), await db.Items.Select(i => ValueTuple.Create(i.Title, i.Year)).SingleAsync());
    }

    [Fact]
    public async Task TelegramVideo_WithoutPublicUrl_Skipped()
    {
        var noUrl = new PostProcessor(db, new FakeProbe(), new LibraryWriter(root), refresh, Opt with { PublicUrl = null });
        await noUrl.ProcessAsync(Video("Heat - 1995", "h.mp4"), default);
        Assert.Empty(db.Items);
    }

    [Fact]
    public void StreamKey_SecretOrLegacyPassword_BoundToMessage()
    {
        Assert.True(TelegramStream.Valid(Opt, 1, 5, TelegramStream.Key("s", 1, 5)));
        Assert.True(TelegramStream.Valid(Opt, 1, 5, TelegramStream.Key("pw", 1, 5))); // links from before the secret
        Assert.False(TelegramStream.Valid(Opt, 1, 6, TelegramStream.Key("s", 1, 5)));
        Assert.False(TelegramStream.Valid(Opt with { Password = "new" }, 1, 5, TelegramStream.Key("pw", 1, 5)));
        Assert.False(TelegramStream.Valid(Opt, 1, 5, null));
    }

    [Fact]
    public void StreamSecret_CreatedOnce()
    {
        var dir = Path.Combine(root, "data");
        var s = TelegramStream.LoadSecret(dir);
        Assert.Equal(64, s.Length);
        Assert.Equal(s, TelegramStream.LoadSecret(dir));
    }

    [Fact]
    public async Task TelegramVideo_TmdbIdFromInfoPostBefore()
    {
        const string Tmdb = "https://www.themoviedb.org/movie/335984-blade-runner-2049?language=de-DE";
        await pp.ProcessAsync(new Post(1, 4, 7, "Bob", "Titel: Blade Runner 2049", [Tmdb, "https://www.themoviedb.org/person/137427-x"], T0), default);
        await pp.ProcessAsync(Video("Blade Runner 2049 - 2017", "x.mp4"), default);
        var i = await db.Items.SingleAsync(x => x.Status == ItemStatus.Angelegt);
        Assert.Equal(335984, i.TmdbId);
        var nfo = File.ReadAllText(Path.Combine(root, "Blade Runner 2049 (2017)", "movie.nfo"));
        Assert.Contains("<uniqueid type=\"tmdb\" default=\"true\">335984</uniqueid>", nfo);
        Assert.DoesNotContain("<plot>", nfo); // Jellyfin takes it from TMDb
    }

    [Fact]
    public async Task TelegramVideo_InfoPostOfPreviousFilmNotUsed()
    {
        await pp.ProcessAsync(new Post(1, 1, 7, "Bob", "Titel: Heat", ["https://www.themoviedb.org/movie/949"], T0), default);
        await pp.ProcessAsync(Video("Blade Runner 2049 - 2017", "x.mp4", msg: 5), default);
        Assert.Null((await db.Items.SingleAsync(x => x.Status == ItemStatus.Angelegt)).TmdbId);
    }

    [Fact]
    public async Task Resync_ResignsStreamLinks_AndAddsTmdbId()
    {
        var old = new PostProcessor(db, new FakeProbe(), new LibraryWriter(root), refresh, Opt with { StreamSecret = null, PublicUrl = "http://old:1" });
        await old.ProcessAsync(Video("Heat - 1995", "h.mp4"), default);
        db.Items.Add(new Item { ChatId = 1, MessageId = 4, Url = "https://www.themoviedb.org/movie/949", Status = ItemStatus.KeinLink });
        await db.SaveChangesAsync();

        await pp.ResyncAsync(default);
        var i = await db.Items.SingleAsync(x => x.Status == ItemStatus.Angelegt);
        Assert.Equal(TelegramStream.Url(Opt, 1, 5), i.Url);
        Assert.Equal(949, i.TmdbId);
        Assert.Equal(i.Url, File.ReadAllText(Path.Combine(root, "Heat (1995)", "Heat (1995).strm")));
    }

    [Fact]
    public async Task Resync_LeavesForeignStreamPathsAlone()
    {
        const string Foreign = "https://a.example/stream/9/9?k=x"; // a site's own /stream/ path, not ours
        await new PostProcessor(db, new FakeProbe(Foreign), new LibraryWriter(root), refresh, Opt).ProcessAsync(P($"Heat (1995) {Foreign}"), default);
        await pp.ResyncAsync(default);
        var i = await db.Items.SingleAsync();
        Assert.Equal((ItemStatus.Angelegt, Foreign), (i.Status, i.Url));
    }
}
