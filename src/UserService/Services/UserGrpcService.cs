using Grpc.Core;
using UserService.Data;
using UserService.Grpc;
using UserService.Observability;

namespace UserService.Services;

public class ChaosState
{
    public string Mode { get; set; } = "normal";
    private int _flakyCounter;

    public void ResetFlaky() => Interlocked.Exchange(ref _flakyCounter, 0);
    public int NextFlakyAttempt() => Interlocked.Increment(ref _flakyCounter);
}

public class UserGrpcService(UsersDbContext db, ChaosState chaos) : UserGrpc.UserGrpcBase
{
    public override async Task<UserReply> GetUser(GetUserRequest request, ServerCallContext context)
    {
        var cid = context.RequestHeaders.GetValue("x-correlation-id") ?? "--------";
        CorrelationContext.Current = cid;
        try
        {
            if (chaos.Mode == "slow")
            {
                CorrelationContext.Log($"[USER gRPC] GetUser({request.Id}) (mode=slow - 5s delay)");
                await Task.Delay(TimeSpan.FromSeconds(5), context.CancellationToken);
            }
            else if (chaos.Mode == "fail")
            {
                CorrelationContext.Log($"[USER gRPC] GetUser({request.Id}) -> Unavailable (mode=fail)");
                throw new RpcException(new Status(StatusCode.Unavailable, "Simulated UserService gRPC outage"));
            }
            else if (chaos.Mode == "flaky")
            {
                var count = chaos.NextFlakyAttempt();
                if (count % 3 != 0)
                {
                    CorrelationContext.Log($"[USER gRPC] GetUser({request.Id}) -> Unavailable (flaky #{count % 3})");
                    throw new RpcException(new Status(StatusCode.Unavailable, "Temporary gRPC glitch"));
                }
                CorrelationContext.Log($"[USER gRPC] GetUser({request.Id}) -> OK (recovered on try #3)");
            }
            else
            {
                CorrelationContext.Log($"[USER gRPC] GetUser({request.Id}) -> OK");
            }

            var user = await db.Users.FindAsync([request.Id], context.CancellationToken);
            if (user is null)
                throw new RpcException(new Status(StatusCode.NotFound, $"User {request.Id} not found"));

            return new UserReply { Id = user.Id, Name = user.Name, Email = user.Email, Tier = user.Tier };
        }
        finally
        {
            CorrelationContext.Current = null;
        }
    }
}
