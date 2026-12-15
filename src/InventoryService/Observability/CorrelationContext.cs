namespace InventoryService.Observability;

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
