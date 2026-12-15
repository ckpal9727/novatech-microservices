using Microsoft.EntityFrameworkCore;

namespace NotificationService.Data;

public class InboxMessage
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public DateTime ProcessedAtUtc { get; set; } = DateTime.UtcNow;
}

public class NotificationLog
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public string CustomerEmail { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
}

public class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<NotificationLog> NotificationLogs => Set<NotificationLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InboxMessage>(entity =>
        {
            entity.HasKey(m => m.EventId);
            entity.Property(m => m.EventType).HasMaxLength(80);
        });

        modelBuilder.Entity<NotificationLog>(entity =>
        {
            entity.HasKey(n => n.Id);
            entity.Property(n => n.CustomerEmail).HasMaxLength(200);
            entity.Property(n => n.EventType).HasMaxLength(80);
            entity.Property(n => n.Subject).HasMaxLength(200);
            entity.Property(n => n.Message).HasMaxLength(500);
            entity.Property(n => n.CorrelationId).HasMaxLength(32);
        });
    }
}
