namespace NorthStar.Domain.Inventory.Enums;

public enum StockReferenceType
{
    None = 0,
    PurchaseReceipt = 1,
    Order = 2,
    Reservation = 3,
    ReservationExpiration = 4,
    StockTransfer = 5,
    ManualAdjustment = 6,
    CustomerReturn = 7,
    DamageReport = 8
}
