using MediatR;
using Microsoft.EntityFrameworkCore;
using OrderService.Data;

namespace OrderService.Queries;

// Read-only Queries (never mutate state, always use AsNoTracking for speed)
public record GetOrdersQuery : IRequest<List<Order>>;
public record GetOrderByIdQuery(int Id) : IRequest<Order?>;
public record GetOutboxQuery : IRequest<List<OutboxMessage>>;

public class GetOrdersHandler(OrdersDbContext db) : IRequestHandler<GetOrdersQuery, List<Order>>
{
    public Task<List<Order>> Handle(GetOrdersQuery request, CancellationToken ct) =>
        db.Orders.AsNoTracking().OrderByDescending(o => o.Id).ToListAsync(ct);
}

public class GetOrderByIdHandler(OrdersDbContext db) : IRequestHandler<GetOrderByIdQuery, Order?>
{
    public Task<Order?> Handle(GetOrderByIdQuery request, CancellationToken ct) =>
        db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == request.Id, ct);
}

public class GetOutboxHandler(OrdersDbContext db) : IRequestHandler<GetOutboxQuery, List<OutboxMessage>>
{
    public Task<List<OutboxMessage>> Handle(GetOutboxQuery request, CancellationToken ct) =>
        db.OutboxMessages.AsNoTracking().OrderByDescending(m => m.CreatedAtUtc).Take(25).ToListAsync(ct);
}
