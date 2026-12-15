using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using UserService.Data;
using UserService.Observability;
using UserService.Services;

var builder = WebApplication.CreateBuilder(args);

// Port 8080 = HTTP/1.1 REST (Gateway/UI), Port 8081 = HTTP/2 gRPC (Internal microservices)
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(8080, o => o.Protocols = HttpProtocols.Http1);
    options.ListenAnyIP(8081, o => o.Protocols = HttpProtocols.Http2);
});

var connString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Server=host.docker.internal,1433;Database=UsersDb;User Id=micro_app;Password=1234;TrustServerCertificate=True;";

builder.Services.AddDbContext<UsersDbContext>(options => options.UseNpgsql(connString));
builder.Services.AddSingleton<ChaosState>();
builder.Services.AddGrpc();

var app = builder.Build();

await EnsureDatabaseReadyAsync(app.Services);

app.Use(async (context, next) =>
{
    var cid = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    CorrelationContext.Current = string.IsNullOrWhiteSpace(cid) ? Guid.NewGuid().ToString("N")[..8] : cid;
    try { await next(); }
    finally { CorrelationContext.Current = null; }
});

app.MapGrpcService<UserGrpcService>();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "UserService", database = "UsersDb", grpcPort = 8081 }));
app.MapGet("/users/chaos", (ChaosState chaos) => Results.Ok(new { chaosMode = chaos.Mode }));

app.MapPost("/users/chaos", (string mode, ChaosState chaos) =>
{
    var normalized = mode.ToLowerInvariant();
    chaos.Mode = normalized is "slow" or "fail" or "flaky" ? normalized : "normal";
    chaos.ResetFlaky();
    CorrelationContext.Log($"[USER] >>> Chaos mode set to: {chaos.Mode.ToUpper()} <<<");
    return Results.Ok(new { chaosMode = chaos.Mode });
});

app.MapGet("/users", async (UsersDbContext db) =>
    Results.Ok(await db.Users.OrderBy(u => u.Id).ToListAsync()));

app.MapGet("/users/{id:int}", async (int id, UsersDbContext db, CancellationToken ct) =>
{
    var user = await db.Users.FindAsync([id], ct);
    return user is not null ? Results.Ok(user) : Results.NotFound(new { message = $"User {id} not found" });
});

app.MapPost("/users", async (CreateUserDto dto, UsersDbContext db) =>
{
    if (await db.Users.AnyAsync(u => u.Email == dto.Email))
        return Results.Conflict(new { message = "Email already registered." });

    var user = new User { Name = dto.Name, Email = dto.Email, Tier = dto.Tier ?? "Standard" };
    db.Users.Add(user);
    await db.SaveChangesAsync();
    return Results.Created($"/users/{user.Id}", user);
});

app.Run();

static async Task EnsureDatabaseReadyAsync(IServiceProvider services)
{
    for (var attempt = 1; attempt <= 15; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
            await db.Database.MigrateAsync();

            if (!await db.Users.AnyAsync())
            {
                db.Users.AddRange(
                    new User { Name = "Alice Smith", Email = "alice@shop.dev", Tier = "VIP" },
                    new User { Name = "Bob Jones", Email = "bob@shop.dev", Tier = "Gold" },
                    new User { Name = "Clara Patel", Email = "clara@shop.dev", Tier = "Standard" }
                );
                await db.SaveChangesAsync();
            }
            Console.WriteLine("[USER] Connected to SQL Server (UsersDb) + gRPC (:8081) ready.");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            Console.WriteLine($"[USER] Waiting for SQL Server (attempt {attempt}/15): {ex.Message}");
            await Task.Delay(2000);
        }
    }
}

public record CreateUserDto(string Name, string Email, string? Tier);
