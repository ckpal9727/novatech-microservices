using Microsoft.EntityFrameworkCore;

namespace OrderService.Data;

public class Order
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string CustomerEmail { get; set; } = string.Empty;
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalAmount { get; set; }
    public string Status { get; set; } = "Pending";
    public string? FailureReason { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class IdempotencyKey
{
    public string Key { get; set; } = string.Empty;
    public string Status { get; set; } = "InProgress";
    public int? OrderId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
    public string? LastError { get; set; }
}

public class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.CustomerName).HasMaxLength(120);
            entity.Property(o => o.CustomerEmail).HasMaxLength(200);
            entity.Property(o => o.ProductName).HasMaxLength(160);
            entity.Property(o => o.UnitPrice).HasColumnType("decimal(18,2)");
            entity.Property(o => o.TotalAmount).HasColumnType("decimal(18,2)");
            entity.Property(o => o.Status).HasMaxLength(32);
            entity.Property(o => o.FailureReason).HasMaxLength(300);
            entity.Property(o => o.CorrelationId).HasMaxLength(32);
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.HasKey(i => i.Key);
            entity.Property(i => i.Key).HasMaxLength(100);
            entity.Property(i => i.Status).HasMaxLength(24);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.EventType).HasMaxLength(80);
            entity.Property(m => m.CorrelationId).HasMaxLength(32);
            entity.HasIndex(m => m.ProcessedAtUtc);
        });
    }
}
