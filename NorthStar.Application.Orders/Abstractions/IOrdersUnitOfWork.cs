namespace NorthStar.Application.Orders.Abstractions;

public enum OrdersUniqueConstraintKind
{
    Unknown = 0,
    OrderNumber = 1,
    IdempotencyKey = 2,
    ProcessedPaymentEvent = 3
}

public sealed class OrdersConcurrencyConflictException(string message, Exception innerException)
    : Exception(message, innerException);

public sealed class OrdersUniqueConstraintException(
    OrdersUniqueConstraintKind kind,
    string message,
    Exception innerException) : Exception(message, innerException)
{
    public OrdersUniqueConstraintKind Kind { get; } = kind;
}

public interface IOrdersUnitOfWork
{
    Task BeginAsync(CancellationToken cancellationToken);
    Task CommitAsync(CancellationToken cancellationToken);
    Task RollbackAsync(CancellationToken cancellationToken);
}
