namespace NorthStar.Domain.Orders.Enums;

public enum PaymentStatus
{
    Pending = 1,
    Authorized = 2,
    Captured = 3,
    Failed = 4,
    Refunded = 5,
    Cancelled = 6
}
