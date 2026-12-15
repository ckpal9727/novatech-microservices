using MassTransit;
using Microsoft.EntityFrameworkCore;
using NotificationService.Consumers;
using NotificationService.Data;

var builder = WebApplication.CreateBuilder(args);

var connString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Server=host.docker.internal,1433;Database=NotificationsDb;User Id=micro_app;Password=1234;TrustServerCertificate=True;";

builder.Services.AddDbContext<NotificationsDbContext>(options => options.UseNpgsql(connString));

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<OrderOutcomeConsumer>();
    x.UsingRabbitMq((ctx, cfg) =>
    {
        var host = builder.Configuration["RabbitMq:Host"] ?? "rabbitmq";
        var vhost = builder.Configuration["RabbitMq:VHost"] ?? "/";
        var user = builder.Configuration["RabbitMq:User"] ?? "guest";
        var pass = builder.Configuration["RabbitMq:Pass"] ?? "guest";
        cfg.Host(host, vhost, h =>
        {
            h.Username(user);
            h.Password(pass);
        });
        cfg.UseMessageRetry(r => r.Interval(3, TimeSpan.FromSeconds(2)));
        cfg.ConfigureEndpoints(ctx);
    });
});

var app = builder.Build();

await EnsureDatabaseReadyAsync(app.Services);

app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "NotificationService", database = "NotificationsDb" }));

app.MapGet("/notifications", async (NotificationsDbContext db) =>
    Results.Ok(await db.NotificationLogs.OrderByDescending(n => n.Id).Take(30).ToListAsync()));

app.Run();

static async Task EnsureDatabaseReadyAsync(IServiceProvider services)
{
    for (var attempt = 1; attempt <= 15; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
            await db.Database.MigrateAsync();
            Console.WriteLine("[NOTIFICATION] Connected to SQL Server (NotificationsDb) successfully.");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            Console.WriteLine($"[NOTIFICATION] Waiting for SQL Server (attempt {attempt}/15): {ex.Message}");
            await Task.Delay(2000);
        }
    }
}
