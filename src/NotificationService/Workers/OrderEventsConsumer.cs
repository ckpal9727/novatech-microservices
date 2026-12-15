using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NotificationService.Data;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Workers;

public class OrderEventsConsumer(IServiceProvider services, IConfiguration config) : BackgroundService
{
    private const string ExchangeName = "ecommerce.events";
    private const string QueueName = "notification-service.order-events";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var host = config["RabbitMq:Host"] ?? "rabbitmq";
        var user = config["RabbitMq:User"] ?? "guest";
        var pass = config["RabbitMq:Pass"] ?? "guest";

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var factory = new ConnectionFactory { HostName = host, UserName = user, Password = pass };
                await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await channel.ExchangeDeclareAsync(ExchangeName, ExchangeType.Topic, durable: true, cancellationToken: stoppingToken);
                await channel.QueueDeclareAsync(QueueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(QueueName, ExchangeName, "order.#", cancellationToken: stoppingToken);

                Console.WriteLine("[NOTIFICATION] Connected to RabbitMQ & listening on 'order.#'...");

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    var cid = ea.BasicProperties.CorrelationId ?? "--------";
                    var messageIdStr = ea.BasicProperties.MessageId;
                    var eventId = Guid.TryParse(messageIdStr, out var parsed) ? parsed : Guid.NewGuid();
                    var json = Encoding.UTF8.GetString(ea.Body.ToArray());

                    await HandleOrderEventAsync(eventId, ea.RoutingKey, cid, json, stoppingToken);
                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                };

                await channel.BasicConsumeAsync(QueueName, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NOTIFICATION] RabbitMQ connection retry in 3s: {ex.Message}");
                await Task.Delay(3000, stoppingToken);
            }
        }
    }

    private async Task HandleOrderEventAsync(Guid eventId, string eventType, string cid, string json, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var orderId = root.GetProperty("orderId").GetInt32();
        var customerName = root.GetProperty("customerName").GetString() ?? "Customer";
        var email = root.GetProperty("customerEmail").GetString() ?? "customer@shop.dev";
        var productName = root.GetProperty("productName").GetString() ?? "Item";
        var total = root.GetProperty("totalAmount").GetDecimal();
        var reason = root.TryGetProperty("failureReason", out var rProp) && rProp.ValueKind == JsonValueKind.String
            ? rProp.GetString()
            : null;

        var isConfirmed = eventType == "order.confirmed";
        var subject = isConfirmed
            ? $"Order #{orderId} Confirmed — {productName}"
            : $"Order #{orderId} Cancelled — Refund / Stock Released";
        var message = isConfirmed
            ? $"Hi {customerName}, your order for {productName} (${total:N2}) is confirmed and queued for dispatch."
            : $"Hi {customerName}, your order for {productName} (${total:N2}) was cancelled: {reason ?? "Transaction aborted"}.";

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Inbox Pattern: INSERT EventId inside the SAME SQL transaction to block duplicate RabbitMQ deliveries
            db.InboxMessages.Add(new InboxMessage { EventId = eventId, EventType = eventType });
            db.NotificationLogs.Add(new NotificationLog
            {
                OrderId = orderId,
                CustomerEmail = email,
                EventType = eventType,
                Subject = subject,
                Message = message,
                CorrelationId = cid
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{cid}] [INBOX + NOTIFY] Processed '{eventType}' for Order #{orderId} -> Email queued to {email}");
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{cid}] [INBOX] Duplicate EventId {eventId:N} ignored safely!");
        }
    }
}
