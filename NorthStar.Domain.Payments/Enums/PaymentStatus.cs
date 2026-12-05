namespace NorthStar.Domain.Payments.Enums;

public enum PaymentStatus
{
    Pending = 1,
    Processing = 2,
    Succeeded = 3,
    Failed = 4,
    Expired = 5,
    Cancelled = 6,
    Refunded = 7
}
