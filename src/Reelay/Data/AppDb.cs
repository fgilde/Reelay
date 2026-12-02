using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Reelay.Data;

public enum ItemStatus { Angelegt, Pruefen, KeinLink, Tot, Ignoriert }

public class AppSettings
{
    public int Id { get; set; } = 1;
    public DateTimeOffset? LegalAcceptedAt { get; set; }
    public int BackfillDefault { get; set; } = 200;
    public bool LinkCheckEnabled { get; set; } = true;
}

public class Chat
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Subscribed { get; set; }
    public int LastSeenMessageId { get; set; }
}

public class Item
{
    public int Id { get; set; }
    public long ChatId { get; set; }
    public int MessageId { get; set; }
    public long SenderId { get; set; }
    public string SenderName { get; set; } = "";
    public string Url { get; set; } = "";
    public string AlternativeUrls { get; set; } = "";
    public string? Title { get; set; }
    public int? Year { get; set; }
    public ItemStatus Status { get; set; }
    public string? Folder { get; set; }
    public string PostText { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? LastChecked { get; set; }
    public int Failures { get; set; }
    public int? TmdbId { get; set; }
}

public class AppDb(DbContextOptions<AppDb> o) : DbContext(o)
{
    public DbSet<AppSettings> Settings => Set<AppSettings>();
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<Item> Items => Set<Item>();

    // EnsureCreated never changes an existing database; columns added later are patched in here
    public void Upgrade()
    {
        try { Database.ExecuteSqlRaw("ALTER TABLE Items ADD COLUMN TmdbId INTEGER NULL"); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.Message.Contains("duplicate column")) { }
    }

    public async Task<AppSettings> GetSettingsAsync()
    {
        var s = await Settings.FindAsync(1);
        if (s is null) { s = new AppSettings(); Settings.Add(s); await SaveChangesAsync(); }
        return s;
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Chat>().Property(c => c.Id).ValueGeneratedNever();
        b.Entity<Item>().HasIndex(i => new { i.ChatId, i.MessageId, i.Url }).IsUnique();
        b.Entity<Item>().Property(i => i.Status).HasConversion<string>();
    }

    // SQLite can't compare/sort DateTimeOffset; store as UTC ticks.
    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<DateTimeOffset>().HaveConversion<UtcTicks>();
        c.Properties<DateTimeOffset?>().HaveConversion<UtcTicksNullable>();
    }

    sealed class UtcTicks() : ValueConverter<DateTimeOffset, long>(d => d.UtcTicks, t => new DateTimeOffset(t, TimeSpan.Zero));

    sealed class UtcTicksNullable() : ValueConverter<DateTimeOffset?, long?>(
        d => d.HasValue ? d.Value.UtcTicks : null, t => t.HasValue ? new DateTimeOffset(t.Value, TimeSpan.Zero) : null);
}
