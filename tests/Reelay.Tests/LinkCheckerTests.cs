using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Reelay.Tests;

public sealed class LinkCheckerTests : IDisposable
{
    const string Old = "https://a.example/old.mp4", Alt = "https://b.example/alt.mp4";
    readonly SqliteConnection conn = new("DataSource=:memory:");
    readonly string root = Path.Combine(Path.GetTempPath(), "reelay-lc-" + Guid.NewGuid().ToString("N"));
    readonly AppDb db;
    readonly JellyfinRefresher refresh = Fakes.Refresher();
    readonly LibraryWriter writer;
    static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public LinkCheckerTests()
    {
        conn.Open();
        db = new AppDb(new DbContextOptionsBuilder<AppDb>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        Directory.CreateDirectory(root);
        writer = new LibraryWriter(root);
    }

    public void Dispose()
    {
        db.Dispose(); conn.Dispose();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    Item Seed(int failures, string alts = "")
    {
        var folder = writer.Write("Heat", 1995, Old, "plot");
        var i = new Item { Url = Old, AlternativeUrls = alts, Title = "Heat", Year = 1995, Status = ItemStatus.Angelegt, Folder = folder, PostText = "plot", Failures = failures };
        db.Items.Add(i); db.SaveChanges();
        return i;
    }

    Task Run(params string[] alive) => new LinkChecker(db, new FakeProbe(alive), writer, refresh).CheckAllAsync(Now, CancellationToken.None);

    [Fact]
    public async Task Dead_TwoTimes_KeepsItem()
    {
        var i = Seed(1);
        await Run();
        Assert.Equal(2, i.Failures);
        Assert.Equal(ItemStatus.Angelegt, i.Status);
        Assert.Equal(Now, i.LastChecked);
    }

    [Fact]
    public async Task Dead_ThreeTimes_UsesAlternative()
    {
        var i = Seed(2, Alt);
        await Run(Alt);
        Assert.Equal(Alt, i.Url);
        Assert.Equal("", i.AlternativeUrls);
        Assert.Equal(0, i.Failures);
        Assert.Contains(Alt, File.ReadAllText(Path.Combine(root, i.Folder!, i.Folder + ".strm")));
    }

    [Fact]
    public async Task Dead_ThreeTimes_NoAlternative_Tot()
    {
        var i = Seed(2);
        var folder = i.Folder!;
        await Run();
        Assert.Equal(ItemStatus.Tot, i.Status);
        Assert.False(Directory.Exists(Path.Combine(root, folder)));
        Assert.Equal(1, refresh.PendingChanges);
    }

    [Fact]
    public async Task Alive_ResetsFailures()
    {
        var i = Seed(2);
        await Run(Old);
        Assert.Equal(0, i.Failures);
        Assert.Equal(ItemStatus.Angelegt, i.Status);
    }

    [Fact]
    public async Task ItemChangedDuringCheck_IsNotOverwritten()
    {
        Seed(2);
        var other = new Item { MessageId = 2, Url = Alt, Title = "Ronin", Year = 1998, Status = ItemStatus.Angelegt, Folder = writer.Write("Ronin", 1998, Alt, "p"), Failures = 2 };
        db.Items.Add(other); db.SaveChanges();
        // user ignores the second item while the first one is being probed
        var probe = new FakeProbe { OnProbe = u => { if (u == Old) db.Items.Where(x => x.Id == other.Id).ExecuteUpdate(s => s.SetProperty(x => x.Status, ItemStatus.Ignoriert)); } };
        await new LinkChecker(db, probe, writer, refresh).CheckAllAsync(Now, CancellationToken.None);
        Assert.Equal(ItemStatus.Ignoriert, db.Items.AsNoTracking().Single(x => x.Id == other.Id).Status);
    }

    [Fact]
    public async Task BadItem_DoesNotBlockOthers()
    {
        var bad = new Item { MessageId = 99, Url = Old, Title = "X", Year = null, Status = ItemStatus.Angelegt, Failures = 2 };
        db.Items.Add(bad); db.SaveChanges();
        var good = Seed(2);
        await Run();
        Assert.Equal(ItemStatus.Tot, good.Status);
        Assert.Equal(Now, good.LastChecked);
        Assert.Equal(ItemStatus.Angelegt, bad.Status);
    }
}
