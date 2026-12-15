namespace Shared.Contracts;

public record OrderOutcomeEvent(
    int OrderId,
    int UserId,
    string CustomerName,
    string CustomerEmail,
    string ProductName,
    int Quantity,
    decimal TotalAmount,
    string Status,
    string? FailureReason,
    string EventType,
    string CorrelationId);
