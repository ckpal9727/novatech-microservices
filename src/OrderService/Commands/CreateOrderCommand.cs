using System.Diagnostics;
using System.Text.Json;
using Grpc.Core;
using MediatR;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;
using OrderService.Observability;
using UserService.Grpc;

namespace OrderService.Commands;

public record CreateOrderCommand(int UserId, int ProductId, int Quantity, string? IdempotencyKey)
    : IRequest<CreateOrderResult>;

public record CreateOrderResult(int StatusCode, object Body, bool IsIdempotentReplay = false, int? CreatedOrderId = null);

public class CreateOrderHandler(OrdersDbContext db, IHttpClientFactory httpFactory, UserGrpc.UserGrpcClient userGrpc)
    : IRequestHandler<CreateOrderCommand, CreateOrderResult>
{
    public async Task<CreateOrderResult> Handle(CreateOrderCommand cmd, CancellationToken ct)
    {
        if (cmd.Quantity <= 0)
            return new CreateOrderResult(400, new { error = "Quantity must be at least 1." });

        var sw = Stopwatch.StartNew();
        var cid = CorrelationContext.Current ?? "--------";
        var idempotencyKey = cmd.IdempotencyKey?.Trim();

        // 1. Atomic SQL Idempotency Claim
        if (!string.IsNullOrEmpty(idempotencyKey))
        {
            db.IdempotencyKeys.Add(new IdempotencyKey { Key = idempotencyKey, Status = "InProgress" });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                var existingKey = await db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Key == idempotencyKey, ct);
                if (existingKey is { Status: "Completed", OrderId: not null })
                {
                    var existingOrder = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == existingKey.OrderId.Value, ct);
                    if (existingOrder is not null)
                    {
                        CorrelationContext.Log($"[IDEMPOTENCY] Replay '{idempotencyKey}' -> Order #{existingOrder.Id}");
                        return new CreateOrderResult(200, existingOrder, IsIdempotentReplay: true);
                    }
                }

                CorrelationContext.Log($"[IDEMPOTENCY] Race blocked for '{idempotencyKey}' (409 Conflict)");
                return new CreateOrderResult(409, new { error = "Order request with this Idempotency-Key is already in progress." });
            }
        }

        // 2. Validate Customer via internal gRPC UserService (CircuitBreaker -> Retry -> Timeout)
        string customerName, customerEmail;
        try
        {
            CorrelationContext.Log($"[ORDER] Calling UserService via gRPC for User #{cmd.UserId}...");
            var userReply = await userGrpc.GetUserAsync(new GetUserRequest { Id = cmd.UserId }, cancellationToken: ct);
            customerName = userReply.Name;
            customerEmail = userReply.Email;
        }
        catch (RpcException rpcEx) when (rpcEx.StatusCode == StatusCode.NotFound)
        {
            await ReleaseIdempotencyAsync(idempotencyKey, ct);
            return new CreateOrderResult(400, new { error = $"User #{cmd.UserId} does not exist." });
        }
        catch (Exception ex)
        {
            await ReleaseIdempotencyAsync(idempotencyKey, ct);
            CorrelationContext.Log($"[ORDER] UserService gRPC failed in {sw.ElapsedMilliseconds}ms ({ex.GetType().Name})");
            return new CreateOrderResult(503, new { error = "UserService unavailable", detail = ex.Message, elapsedMs = sw.ElapsedMilliseconds });
        }

        // 3. SAGA STEP 1: Save Order locally as Pending
        var order = new Order
        {
            UserId = cmd.UserId,
            CustomerName = customerName,
            CustomerEmail = customerEmail,
            ProductId = cmd.ProductId,
            ProductName = "Pending Lookup",
            Quantity = cmd.Quantity,
            Status = "Pending",
            CorrelationId = cid
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        CorrelationContext.Log($"[SAGA 1/3] Order #{order.Id} saved as Pending");

        // 4. SAGA STEP 2: Reserve Stock in InventoryService
        var invClient = httpFactory.CreateClient("InventoryClient");
        var reserveRes = await invClient.PostAsJsonAsync("/inventory/reserve", new { cmd.ProductId, cmd.Quantity }, ct);
        if (!reserveRes.IsSuccessStatusCode)
        {
            var errJson = await reserveRes.Content.ReadAsStringAsync(ct);
            order.Status = "Cancelled";
            order.FailureReason = "Insufficient inventory";
            await db.SaveChangesAsync(ct);
            await ReleaseIdempotencyAsync(idempotencyKey, ct);
            CorrelationContext.Log($"[SAGA 2/3 FAILED] Stock unavailable -> Order #{order.Id} Cancelled");
            return new CreateOrderResult(409, new { error = "Insufficient stock or product not found.", detail = errJson, order });
        }

        using var pDoc = JsonDocument.Parse(await reserveRes.Content.ReadAsStringAsync(ct));
        var productName = pDoc.RootElement.GetProperty("name").GetString() ?? "Product";
        var unitPrice = pDoc.RootElement.GetProperty("price").GetDecimal();
        var total = unitPrice * cmd.Quantity;

        order.ProductName = productName;
        order.UnitPrice = unitPrice;
        order.TotalAmount = total;
        CorrelationContext.Log($"[SAGA 2/3] Reserved {cmd.Quantity}x '{productName}' (${total})");

        // 5. SAGA STEP 3: Payment Authorization (Totals > $5,000 decline to demonstrate Saga Rollback!)
        if (total > 5000m)
        {
            CorrelationContext.Log($"[SAGA 3/3 FAILED] Payment declined (${total} > $5,000 limit). Compensating...");
            await invClient.PostAsJsonAsync("/inventory/release", new { cmd.ProductId, cmd.Quantity }, ct);

            order.Status = "Cancelled";
            order.FailureReason = $"Payment declined (${total:N2} exceeds $5,000 limit)";

            await SaveOutcomeWithOutboxAsync(order, "order.cancelled", idempotencyKey, cid, ct);
            CorrelationContext.Log($"[SAGA COMPENSATED] Stock restored & Order #{order.Id} Cancelled");
            return new CreateOrderResult(402, new { error = order.FailureReason, order });
        }

        // 6. SAGA SUCCESS + Transactional Outbox
        order.Status = "Confirmed";
        await SaveOutcomeWithOutboxAsync(order, "order.confirmed", idempotencyKey, cid, ct);
        CorrelationContext.Log($"[SAGA COMPLETED] Order #{order.Id} Confirmed + Outbox saved in {sw.ElapsedMilliseconds}ms");
        return new CreateOrderResult(201, order, CreatedOrderId: order.Id);
    }

    private async Task ReleaseIdempotencyAsync(string? key, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key)) return;
        db.ChangeTracker.Clear();
        await db.IdempotencyKeys.Where(k => k.Key == key && k.Status == "InProgress").ExecuteDeleteAsync(ct);
    }

    private async Task SaveOutcomeWithOutboxAsync(Order order, string eventType, string? key, string cid, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(key))
        {
            var keyRow = await db.IdempotencyKeys.FindAsync([key], ct);
            if (keyRow is not null)
            {
                keyRow.Status = "Completed";
                keyRow.OrderId = order.Id;
            }
        }

        var payload = JsonSerializer.Serialize(new
        {
            orderId = order.Id,
            userId = order.UserId,
            customerName = order.CustomerName,
            customerEmail = order.CustomerEmail,
            productName = order.ProductName,
            quantity = order.Quantity,
            totalAmount = order.TotalAmount,
            status = order.Status,
            failureReason = order.FailureReason
        });

        db.OutboxMessages.Add(new OutboxMessage
        {
            EventType = eventType,
            Payload = payload,
            CorrelationId = cid
        });

        await db.SaveChangesAsync(ct);
    }
}
