using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using OrderService.Commands;
using OrderService.Data;
using OrderService.Observability;
using OrderService.Queries;
using OrderService.Workers;
using Polly;
using Polly.Timeout;
using UserService.Grpc;

var builder = WebApplication.CreateBuilder(args);

var connString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Server=host.docker.internal,1433;Database=OrdersDb;User Id=micro_app;Password=1234;TrustServerCertificate=True;";

builder.Services.AddDbContext<OrdersDbContext>(options => options.UseNpgsql(connString));
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<Program>());
builder.Services.AddTransient<CorrelationIdHandler>();
builder.Services.AddHostedService<OutboxPublisherWorker>();

builder.Services.AddMassTransit(x =>
{
    x.UsingRabbitMq((ctx, cfg) =>
    {
        var host = builder.Configuration["RabbitMq:Host"] ?? "rabbitmq";
        var vhost = builder.Configuration["RabbitMq:VHost"] ?? "/";
        var user = builder.Configuration["RabbitMq:User"] ?? "guest";
        var pass = builder.Configuration["RabbitMq:Pass"] ?? "guest";
        cfg.Host(host, vhost, h => { h.Username(user); h.Password(pass); });
    });
});

// Phase 3 Resilience Pipeline wrapping internal gRPC UserClient (HTTP/2 on :8081)
var userGrpcUrl = builder.Configuration["UserGrpcUrl"] ?? "http://user-service:8081";
builder.Services.AddGrpcClient<UserGrpc.UserGrpcClient>(o => o.Address = new Uri(userGrpcUrl))
    .AddHttpMessageHandler<CorrelationIdHandler>()
    .AddResilienceHandler("user-resilience", pipeline =>
    {
        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            SamplingDuration = TimeSpan.FromSeconds(30),
            FailureRatio = 0.5,
            MinimumThroughput = 2,
            BreakDuration = TimeSpan.FromSeconds(15),
            OnOpened = args => { CorrelationContext.Log($"[CIRCUIT OPEN] Cut off UserService for {args.BreakDuration.TotalSeconds}s"); return default; },
            OnHalfOpened = _ => { CorrelationContext.Log("[CIRCUIT HALF-OPEN] Probing UserService..."); return default; },
            OnClosed = _ => { CorrelationContext.Log("[CIRCUIT CLOSED] UserService recovered!"); return default; }
        });

        pipeline.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(400),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            OnRetry = args => { CorrelationContext.Log($"[RETRY #{args.AttemptNumber + 1}] Waiting {args.RetryDelay.TotalMilliseconds:F0}ms..."); return default; }
        });

        pipeline.AddTimeout(new TimeoutStrategyOptions
        {
            Timeout = TimeSpan.FromSeconds(1.5),
            OnTimeout = _ => { CorrelationContext.Log("[TIMEOUT] UserService attempt cut off at 1.5s"); return default; }
        });
    });

var inventoryServiceUrl = builder.Configuration["InventoryServiceUrl"] ?? "http://inventory-service:8080";
builder.Services.AddHttpClient("InventoryClient", c =>
{
    c.BaseAddress = new Uri(inventoryServiceUrl);
    c.Timeout = TimeSpan.FromSeconds(3);
}).AddHttpMessageHandler<CorrelationIdHandler>();

var app = builder.Build();

await EnsureDatabaseReadyAsync(app.Services);

// Correlation ID middleware
app.Use(async (context, next) =>
{
    var cid = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(cid)) cid = Guid.NewGuid().ToString("N")[..8];

    CorrelationContext.Current = cid;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Correlation-Id"] = cid;
        return Task.CompletedTask;
    });

    try { await next(); }
    finally { CorrelationContext.Current = null; }
});

app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "OrderService", database = "OrdersDb" }));

// CQRS Queries
app.MapGet("/orders", async (IMediator mediator) =>
    Results.Ok(await mediator.Send(new GetOrdersQuery())));

app.MapGet("/orders/{id:int}", async (int id, IMediator mediator) =>
    await mediator.Send(new GetOrderByIdQuery(id)) is { } order
        ? Results.Ok(order)
        : Results.NotFound(new { message = $"Order {id} not found" }));

app.MapGet("/orders/outbox", async (IMediator mediator) =>
    Results.Ok(await mediator.Send(new GetOutboxQuery())));

// CQRS Command
app.MapPost("/orders", async (CreateOrderDto dto, HttpRequest request, IMediator mediator) =>
{
    var key = request.Headers["Idempotency-Key"].FirstOrDefault();
    var result = await mediator.Send(new CreateOrderCommand(dto.UserId, dto.ProductId, dto.Quantity, key));

    if (result.IsIdempotentReplay)
        request.HttpContext.Response.Headers["X-Idempotent-Replay"] = "true";

    return result.StatusCode == 201 && result.CreatedOrderId is not null
        ? Results.Created($"/orders/{result.CreatedOrderId}", result.Body)
        : Results.Json(result.Body, statusCode: result.StatusCode);
});

app.Run();

static async Task EnsureDatabaseReadyAsync(IServiceProvider services)
{
    for (var attempt = 1; attempt <= 15; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            await db.Database.MigrateAsync();
            Console.WriteLine("[ORDER] Connected to SQL Server (OrdersDb) successfully.");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            Console.WriteLine($"[ORDER] Waiting for SQL Server (attempt {attempt}/15): {ex.Message}");
            await Task.Delay(2000);
        }
    }
}

public record CreateOrderDto(int UserId, int ProductId, int Quantity = 1);
