using Microsoft.EntityFrameworkCore;

namespace YousefAi.Server.Data;

/// <summary>
/// Every table that will ever sync carries Revision / UpdatedAt / DeletedAt from day one,
/// even though sync itself is phase 8. Adding the columns later would mean a migration over
/// live user data; adding them now costs nothing.
/// Timestamps are UTC DateTime: Npgsql stores them as timestamptz and SQLite can still compare
/// them, which keeps the same queries working on the real database and in the test run.
/// </summary>
public abstract class SyncableEntity
{
    public long Revision { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
}

public class Device : SyncableEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "جهاز";
    public string Platform { get; set; } = "android";
    public string? AppVersion { get; set; }
    public string? PublicKey { get; set; }

    /// <summary>Only the hash of the bearer token is stored; the token itself is shown once.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTime TokenIssuedAt { get; set; } = DateTime.UtcNow;
    public DateTime TokenExpiresAt { get; set; } = DateTime.UtcNow.AddDays(90);
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public List<Conversation> Conversations { get; set; } = new();
}

public class Conversation : SyncableEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string Title { get; set; } = "محادثة";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Message> Messages { get; set; } = new();
}

public class Message : SyncableEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public Conversation? Conversation { get; set; }
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
    public string? ToolName { get; set; }
    public string Status { get; set; } = "SENT";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class UsageEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? DeviceId { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Endpoint { get; set; } = "chat";
    public string Model { get; set; } = string.Empty;
    public int InputChars { get; set; }
    public int OutputChars { get; set; }
    public int StatusCode { get; set; }
    public int LatencyMs { get; set; }
}

public class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? DeviceId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public DateTime At { get; set; } = DateTime.UtcNow;
}

public class RemoteConfigEntry
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<UsageEvent> UsageEvents => Set<UsageEvent>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<RemoteConfigEntry> RemoteConfig => Set<RemoteConfigEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Device>(e =>
        {
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.TokenHash).HasMaxLength(128);
        });

        modelBuilder.Entity<Conversation>(e =>
        {
            e.HasOne(x => x.Device).WithMany(d => d.Conversations).HasForeignKey(x => x.DeviceId);
            e.HasIndex(x => new { x.DeviceId, x.UpdatedAt });
        });

        modelBuilder.Entity<Message>(e =>
        {
            e.HasOne(x => x.Conversation).WithMany(c => c.Messages).HasForeignKey(x => x.ConversationId);
            e.HasIndex(x => new { x.ConversationId, x.CreatedAt });
            e.Property(x => x.Content).HasMaxLength(20000);
        });

        modelBuilder.Entity<UsageEvent>(e =>
        {
            e.HasIndex(x => new { x.DeviceId, x.At });
        });

        modelBuilder.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.At);
        });

        modelBuilder.Entity<RemoteConfigEntry>(e =>
        {
            e.HasKey(x => x.Key);
        });
    }
}
