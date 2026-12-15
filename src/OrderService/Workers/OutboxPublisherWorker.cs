using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using Shared.Contracts;

namespace OrderService.Workers;

public class OutboxPublisherWorker(IServiceProvider services) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingOutboxAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                Console.WriteLine($"[OUTBOX WORKER] Retry loop error: {ex.Message}");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task ProcessPendingOutboxAsync(CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        var publishEndpoint = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        var pending = await db.OutboxMessages
            .Where(m => m.ProcessedAtUtc == null)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(20)
            .ToListAsync(ct);

        if (pending.Count == 0) return;

        foreach (var msg in pending)
        {
            using var doc = JsonDocument.Parse(msg.Payload);
            var root = doc.RootElement;
            var evt = new OrderOutcomeEvent(
                OrderId: root.GetProperty("orderId").GetInt32(),
                UserId: root.GetProperty("userId").GetInt32(),
                CustomerName: root.GetProperty("customerName").GetString() ?? "Customer",
                CustomerEmail: root.GetProperty("customerEmail").GetString() ?? "",
                ProductName: root.GetProperty("productName").GetString() ?? "Item",
                Quantity: root.GetProperty("quantity").GetInt32(),
                TotalAmount: root.GetProperty("totalAmount").GetDecimal(),
                Status: root.GetProperty("status").GetString() ?? "Confirmed",
                FailureReason: root.TryGetProperty("failureReason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null,
                EventType: msg.EventType,
                CorrelationId: msg.CorrelationId);

            await publishEndpoint.Publish(evt, sendCtx =>
            {
                sendCtx.MessageId = msg.Id;
            }, ct);

            msg.ProcessedAtUtc = DateTime.UtcNow;
            msg.LastError = null;
            Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{msg.CorrelationId}] [MASSTRANSIT OUTBOX] Published '{msg.EventType}' (EventId={msg.Id:N})");
        }

        await db.SaveChangesAsync(ct);
    }
}
