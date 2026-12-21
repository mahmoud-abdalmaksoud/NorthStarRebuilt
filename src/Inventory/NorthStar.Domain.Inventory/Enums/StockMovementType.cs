namespace NorthStar.Domain.Inventory.Enums;

public enum StockMovementType
{
    StockIn = 1,
    StockOut = 2,
    Reservation = 3,
    ReservationRelease = 4,
    ReservationFulfillment = 5,
    Adjustment = 6,
    TransferIn = 7,
    TransferOut = 8,
    Return = 9,
    DamagedStock = 10
}
