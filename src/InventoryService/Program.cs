using InventoryService.Data;
using InventoryService.Observability;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Server=host.docker.internal,1433;Database=InventoryDb;User Id=micro_app;Password=YOUR_PASSWORD_HERE;TrustServerCertificate=True;";

builder.Services.AddDbContext<InventoryDbContext>(options => options.UseNpgsql(connString));

var app = builder.Build();

await EnsureDatabaseReadyAsync(app.Services);

app.Use(async (context, next) =>
{
    var cid = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    CorrelationContext.Current = string.IsNullOrWhiteSpace(cid) ? Guid.NewGuid().ToString("N")[..8] : cid;
    try { await next(); }
    finally { CorrelationContext.Current = null; }
});

app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "InventoryService", database = "InventoryDb" }));

app.MapGet("/inventory", async (InventoryDbContext db) =>
    Results.Ok(await db.Products.OrderBy(p => p.Id).ToListAsync()));

app.MapGet("/inventory/{id:int}", async (int id, InventoryDbContext db) =>
{
    var product = await db.Products.FindAsync(id);
    return product is not null ? Results.Ok(product) : Results.NotFound(new { message = $"Product {id} not found" });
});

// Forward Saga Action: Atomic SQL stock reservation (prevents overselling under concurrency)
app.MapPost("/inventory/reserve", async (StockAdjustDto dto, InventoryDbContext db) =>
{
    if (dto.Quantity <= 0)
        return Results.BadRequest(new { error = "Quantity must be positive." });

    var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == dto.ProductId);
    if (product is null)
    {
        CorrelationContext.Log($"[INVENTORY] Product #{dto.ProductId} not found");
        return Results.NotFound(new { error = $"Product #{dto.ProductId} not found." });
    }

    var rowsAffected = await db.Products
        .Where(p => p.Id == dto.ProductId && p.Stock >= dto.Quantity)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - dto.Quantity));

    if (rowsAffected == 0)
    {
        CorrelationContext.Log($"[INVENTORY] Insufficient stock for '{product.Name}' (requested {dto.Quantity})");
        return Results.Conflict(new { error = $"Insufficient stock for '{product.Name}'." });
    }

    var updated = await db.Products.AsNoTracking().FirstAsync(p => p.Id == dto.ProductId);
    CorrelationContext.Log($"[INVENTORY] RESERVED {dto.Quantity}x '{updated.Name}' -> Stock: {updated.Stock}");
    return Results.Ok(new { updated.Id, updated.Name, updated.Price, remainingStock = updated.Stock });
});

// Compensating Saga Action (Undo): Atomically restores stock if payment fails
app.MapPost("/inventory/release", async (StockAdjustDto dto, InventoryDbContext db) =>
{
    if (dto.Quantity <= 0)
        return Results.BadRequest(new { error = "Quantity must be positive." });

    var rowsAffected = await db.Products
        .Where(p => p.Id == dto.ProductId)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + dto.Quantity));

    if (rowsAffected == 0)
        return Results.NotFound(new { error = $"Product #{dto.ProductId} not found." });

    var updated = await db.Products.AsNoTracking().FirstAsync(p => p.Id == dto.ProductId);
    CorrelationContext.Log($"[INVENTORY] COMPENSATED (+{dto.Quantity}) '{updated.Name}' -> Stock restored to {updated.Stock}");
    return Results.Ok(new { updated.Id, updated.Name, remainingStock = updated.Stock });
});

app.MapPost("/inventory/{id:int}/restock", async (int id, int quantity, InventoryDbContext db) =>
{
    var qty = quantity <= 0 ? 5 : quantity;
    var rows = await db.Products
        .Where(p => p.Id == id)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + qty));

    if (rows == 0) return Results.NotFound();
    var updated = await db.Products.AsNoTracking().FirstAsync(p => p.Id == id);
    CorrelationContext.Log($"[INVENTORY] Restocked +{qty} '{updated.Name}' -> Stock: {updated.Stock}");
    return Results.Ok(updated);
});

app.Run();

static async Task EnsureDatabaseReadyAsync(IServiceProvider services)
{
    for (var attempt = 1; attempt <= 15; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            await db.Database.MigrateAsync();

            if (!await db.Products.AnyAsync())
            {
                db.Products.AddRange(
                    new Product { Sku = "TECH-LAP-01", Name = "ProBook Ultra 16\"", Category = "Laptops", Description = "16-inch OLED, 32GB RAM, 1TB NVMe SSD — built for engineers.", Price = 1499.00m, Stock = 12, Badge = "Best Seller" },
                    new Product { Sku = "TECH-AUD-02", Name = "Studio ANC Headphones", Category = "Audio", Description = "Adaptive active noise cancellation with 40-hour battery.", Price = 249.00m, Stock = 25, Badge = "Popular" },
                    new Product { Sku = "TECH-KEY-03", Name = "Tactile Mechanical Keyboard", Category = "Peripherals", Description = "Hot-swappable aluminum frame with wireless multi-host.", Price = 139.00m, Stock = 18, Badge = "New" },
                    new Product { Sku = "TECH-MON-04", Name = "4K UltraWide Creator Display", Category = "Monitors", Description = "34-inch 144Hz curved IPS panel with USB-C 90W power.", Price = 699.00m, Stock = 8, Badge = "Featured" },
                    new Product { Sku = "TECH-DCK-05", Name = "Thunderbolt 4 Pro Dock", Category = "Accessories", Description = "Dual 4K output, 2.5GbE Ethernet, SD 4.0 card reader.", Price = 229.00m, Stock = 15, Badge = "" },
                    new Product { Sku = "TECH-WKS-99", Name = "Enterprise AI Workstation", Category = "Workstations", Description = "Dual-GPU workstation (> $5,000 triggers Saga payment decline demo).", Price = 5499.00m, Stock = 4, Badge = "Saga Demo" }
                );
                await db.SaveChangesAsync();
            }
            Console.WriteLine("[INVENTORY] Connected to SQL Server (InventoryDb) successfully.");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            Console.WriteLine($"[INVENTORY] Waiting for SQL Server (attempt {attempt}/15): {ex.Message}");
            await Task.Delay(2000);
        }
    }
}

public record StockAdjustDto(int ProductId, int Quantity = 1);
