using MassTransit;
using Microsoft.EntityFrameworkCore;
using NotificationService.Data;
using Shared.Contracts;

namespace NotificationService.Consumers;

public class OrderOutcomeConsumer(NotificationsDbContext db) : IConsumer<OrderOutcomeEvent>
{
    public async Task Consume(ConsumeContext<OrderOutcomeEvent> context)
    {
        var msg = context.Message;
        var eventId = context.MessageId ?? Guid.NewGuid();
        var isConfirmed = msg.EventType == "order.confirmed";

        var subject = isConfirmed
            ? $"Order #{msg.OrderId} Confirmed — {msg.ProductName}"
            : $"Order #{msg.OrderId} Cancelled — Refund / Stock Released";
        var body = isConfirmed
            ? $"Hi {msg.CustomerName}, your order for {msg.ProductName} (${msg.TotalAmount:N2}) is confirmed and queued for dispatch."
            : $"Hi {msg.CustomerName}, your order for {msg.ProductName} (${msg.TotalAmount:N2}) was cancelled: {msg.FailureReason ?? "Transaction aborted"}.";

        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        try
        {
            db.InboxMessages.Add(new InboxMessage { EventId = eventId, EventType = msg.EventType });
            db.NotificationLogs.Add(new NotificationLog
            {
                OrderId = msg.OrderId,
                CustomerEmail = msg.CustomerEmail,
                EventType = msg.EventType,
                Subject = subject,
                Message = body,
                CorrelationId = msg.CorrelationId
            });

            await db.SaveChangesAsync(context.CancellationToken);
            await tx.CommitAsync(context.CancellationToken);
            Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{msg.CorrelationId}] [MASSTRANSIT INBOX] Processed '{msg.EventType}' for Order #{msg.OrderId}");
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(context.CancellationToken);
            Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{msg.CorrelationId}] [INBOX] Duplicate EventId {eventId:N} skipped!");
        }
    }
}
