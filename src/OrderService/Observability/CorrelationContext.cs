namespace OrderService.Observability;

public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> _current = new();
    public static string? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    public static void Log(string message) =>
        Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{Current ?? "--------"}] {message}");
}

public class CorrelationIdHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(CorrelationContext.Current))
        {
            request.Headers.Remove("X-Correlation-Id");
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", CorrelationContext.Current);
        }
        return base.SendAsync(request, cancellationToken);
    }
}
